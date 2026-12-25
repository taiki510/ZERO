using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using static Zero.Api.Tests.CareSupport.EnrollmentSteps;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 台帳の登録に足す列・表の書き出しと取り込み（#557、docs/specs/care-enrollment.md 8.4・8.5。EN-17。リスクA）の受入試験。
/// 推測した点：新しい表の種類は care.enrollment_primary_staff_change、ファイルは care/enrollment_primary_staff_change.ndjson、項目名は列の camelCase（今の表と同じ付け方）。
/// 規則の符号は設計メモが決めていないので照らさず、「規則の反し」として拒まれたことと、DB の誤りで落ちたのでないことを照らす。
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "557")]
[Trait("Req", "EN-17")]
public sealed class Issue557EnrollmentExportTests : TenantExportTestBase
{
    private const string Code = "kakuu-01";
    private const string ZeroSystem = Zero.Kernel.Fhir.ZeroFhirCanonical.SidBase + "patient-number";
    private const string EnrollmentFile = "care/enrollment.ndjson";
    private const string LookupFile = "care/source_patient_lookup.ndjson";
    private const string HistoryFile = "care/enrollment_primary_staff_change.ndjson";
    private const string HistoryType = "care.enrollment_primary_staff_change";
    private static readonly string[] CountFields = ["sameKanaCount", "sameBirthDateCount", "sameKanaAndBirthDateCount"];

    /// <summary>この変更より前の形の版（2026-12-24 の main。書いた時点は版30で、#609 の患者の背景が版31を先に使ったので合わせた）。</summary>
    private const int VersionBefore = 31;

    private static readonly Dictionary<string, string?> Sources = new() { [$"CareSupport:Sources:{Code}:Kind"] = "zero" };

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        foreach (var (name, value) in Sources) builder.UseSetting(name, value);
    }

    private sealed record Clinic(TestTenant Tenant, TestStaff Staff, TestStaff ClerkStaff, Browser Browser, Browser Clerk);

    private async Task<Clinic> ClinicAsync()
    {
        var tenant = await CreateTenantAsync(Code, "架空第一クリニック");
        var staff = await CreateStaffAsync(tenant, "test-admin-01", "試験 管理者一", Role.Admin, Role.Physician);
        var clerkStaff = await CreateStaffAsync(tenant, "test-user-01", "架空 事務一", Role.Clerk);
        var (browser, clerk) = (NewBrowser(), NewBrowser());
        Assert.Equal(HttpStatusCode.OK, (await browser.LoginAsync(staff.User, Clock.GetUtcNow())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await clerk.LoginAsync(clerkStaff.User, Clock.GetUtcNow())).StatusCode);
        return new Clinic(tenant, staff, clerkStaff, browser, clerk);
    }

    private static async Task<string> RegisterAsync(Clinic c, int index)
    {
        var person = Person(index);
        person["name"] = $"架空　登録{index}";
        return (await RegisterOkAsync(c.Clerk, person)).Number;
    }

    private static async Task ChangePrimaryAsync(Clinic c, string number, Guid enrollment, int version, Guid? to) =>
        Assert.Equal(HttpStatusCode.OK, (await c.Browser.PostAsync($"/api/care/enrollments/{enrollment:D}/primary-staff", new JsonObject
        {
            ["patientKey"] = SourceKey(ZeroSystem, number), ["expectedVersion"] = version, ["staffId"] = to?.ToString(),
        })).StatusCode);

    private sealed record Scene(Clinic C, string First, string Second, Guid Ended, Guid Reenrolled, Guid Other);

    /// <summary>患者1：主担当つきで登録 → 主担当を外す → 付け直す → 終える → 登録し直す。患者2：主担当なしで登録。見つからない確かめも1つ残す。</summary>
    private async Task<Scene> SceneAsync()
    {
        var c = await ClinicAsync();
        var (first, second) = (await RegisterAsync(c, 1), await RegisterAsync(c, 2));
        var ended = await ConfirmAndEnrollAsync(c.Browser, SourceKey(ZeroSystem, first), c.Staff.StaffId);
        await ChangePrimaryAsync(c, first, ended, 1, null);
        await ChangePrimaryAsync(c, first, ended, 2, c.Staff.StaffId);
        Assert.Equal(HttpStatusCode.OK, (await c.Browser.PostAsync($"/api/care/enrollments/{ended:D}/end", new JsonObject
        {
            ["patientKey"] = SourceKey(ZeroSystem, first), ["expectedVersion"] = 3, ["reason"] = "transferred", ["note"] = null,
        })).StatusCode);
        var again = await ConfirmAndEnrollAsync(c.Browser, SourceKey(ZeroSystem, first));
        var other = await ConfirmAndEnrollAsync(c.Browser, SourceKey(ZeroSystem, second));
        await LookupOkAsync(c.Browser, SourceKey(ZeroSystem, "990010")); // 番号の検査用の数字が合っていてもいなくても、患者は読めない
        return new Scene(c, first, second, ended, again, other);
    }

    private static Task<List<string>> RowsAsync(TestDatabase db, string table, Guid tenant) =>
        TextsAsync(db, $"SELECT (to_jsonb(r) - 'tenant_id')::text FROM care.{table} r WHERE tenant_id = @t ORDER BY id", ("t", tenant));

    private static JsonObject RowOf(List<JsonObject> rows, Guid id) => rows.Single(r => (string?)r["id"] == id.ToString("D"));

    // ======================= 往復 =======================

    /// <summary>終えて登録し直した台帳・主担当の履歴・数が、欠けずに往復する。形の版が上がり、版の30と区別できる。</summary>
    [Fact]
    [Trait("Hazard", "HZ-313")]
    public async Task EN17_enrollments_lookups_with_counts_and_primary_staff_history_survive_a_round_trip()
    {
        var x = await SceneAsync();
        var folder = await ExportOkAsync(x.C.Tenant);
        Assert.True((int)ManifestOf(folder)["formatVersion"]! > VersionBefore);
        Assert.Contains(HistoryFile, FilesOf(folder));
        var target = await NewTargetAsync(Sources);

        await ImportOkAsync(target, folder);

        foreach (var table in new[] { "enrollment", "source_patient_lookup", "enrollment_primary_staff_change" })
        {
            var before = await RowsAsync(Root.Database, table, x.C.Tenant.Id);
            Assert.NotEmpty(before);
            Assert.Equal(before, await RowsAsync(target.Database, table, x.C.Tenant.Id));
        }

        Assert.Equal(5, await CountAsync(target.Database, "SELECT count(*) FROM care.enrollment_primary_staff_change")); // 3（版1〜3）＋登録し直し1＋患者2の1
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM care.enrollment WHERE confirmed_lookup_id IS NULL"));
        // 取り込み先でも、履歴の守りが効いている
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => ExecAsync(target.Database, "DELETE FROM care.enrollment_primary_staff_change"));
    }

    // ======================= 細工 =======================

    private static void EditEnrollment(string folder, Guid id, Action<JsonObject> edit) => Rewrite(folder, EnrollmentFile, rows =>
    {
        edit(RowOf(rows, id));
        return rows;
    });

    /// <summary>その登録の履歴の行（版の順）を書き換える。返した行が、その登録の履歴になる。</summary>
    private static void EditHistory(string folder, Guid enrollment, Func<List<JsonObject>, List<JsonObject>> edit) => Rewrite(folder, HistoryFile, rows =>
    {
        var mine = rows.Where(r => (string?)r["enrollmentId"] == enrollment.ToString("D")).OrderBy(r => (int)r["enrollmentVersion"]!).ToList();
        Assert.NotEmpty(mine);
        var others = rows.Except(mine).ToList();
        return [.. others.Concat(edit(mine)).OrderBy(r => (string?)r["id"], StringComparer.Ordinal)];
    });

    private static void EditLookup(string folder, Func<JsonObject, bool> which, Action<JsonObject> edit) => Rewrite(folder, LookupFile, rows =>
    {
        edit(rows.First(which));
        return rows;
    });

    private static JsonObject Only(List<JsonObject> rows, int version) => rows.Single(r => (int)r["enrollmentVersion"]! == version);

    private static void Tamper(string kind, string folder, Scene x)
    {
        var used = (string)RowOf(RowsOf(folder, EnrollmentFile), x.Reenrolled)["confirmedLookupId"]!;
        var usedByOther = (string)RowOf(RowsOf(folder, EnrollmentFile), x.Other)["confirmedLookupId"]!;
        bool IsUsed(JsonObject r) => (string?)r["id"] == used;
        var (clerk, staff) = (x.C.ClerkStaff.StaffId.ToString("D"), x.C.Staff.StaffId.ToString("D"));
        switch (kind)
        {
            // 確かめの行との組
            case "lookup-unknown": EditEnrollment(folder, x.Reenrolled, r => r["confirmedLookupId"] = Guid.NewGuid().ToString("D")); break;
            case "lookup-of-another-patient":
                // 患者2の確かめを患者1の登録に付ける（患者2の登録は確かめなしにし、「2つが指す」の規則に当たらないようにする）
                EditEnrollment(folder, x.Other, r => r["confirmedLookupId"] = null);
                EditEnrollment(folder, x.Reenrolled, r => r["confirmedLookupId"] = usedByOther);
                break;
            case "lookup-by-another-staff": EditLookup(folder, IsUsed, r => r["lookedUpBy"] = clerk); break;
            case "lookup-not-readable":
                EditLookup(folder, IsUsed, r =>
                {
                    r["result"] = "inactive";
                    foreach (var f in CountFields) r[f] = null;
                });
                break;
            case "lookup-used-twice":
                var ended = (string)RowOf(RowsOf(folder, EnrollmentFile), x.Ended)["confirmedLookupId"]!;
                EditEnrollment(folder, x.Reenrolled, r => r["confirmedLookupId"] = ended); // 同じ患者・同じ職員の、前の登録の確かめ
                break;
            // 数
            case "count-negative": EditLookup(folder, IsUsed, r => r["sameKanaCount"] = -1); break;
            case "count-on-not-found": EditLookup(folder, r => (string?)r["result"] != "readable", r => r["sameBirthDateCount"] = 0); break;
            // 主担当の履歴
            case "history-all-removed": Rewrite(folder, HistoryFile, _ => []); break;
            case "history-first-removed": EditHistory(folder, x.Ended, rows => [.. rows.Skip(1)]); break;
            case "history-middle-removed": EditHistory(folder, x.Ended, rows => [rows[0], rows[2]]); break;
            case "history-last-removed": EditHistory(folder, x.Ended, rows => [rows[0], rows[1]]); break; // 最後の to（なし）と今の主担当が合わない
            case "history-chain-broken":
                EditHistory(folder, x.Ended, rows =>
                {
                    Only(rows, 2)["fromStaffId"] = clerk;
                    return rows;
                });
                break;
            case "history-current-differs": EditEnrollment(folder, x.Other, r => r["primaryStaffId"] = staff); break;
            case "history-first-has-from":
                EditHistory(folder, x.Other, rows =>
                {
                    Only(rows, 1)["fromStaffId"] = clerk;
                    return rows;
                });
                break;
            case "history-version-beyond-enrollment":
                EditHistory(folder, x.Ended, rows =>
                {
                    Only(rows, 3)["enrollmentVersion"] = 99;
                    return rows;
                });
                break;
            case "history-changed-by-clerk":
                EditHistory(folder, x.Ended, rows =>
                {
                    Only(rows, 2)["changedBy"] = clerk;
                    return rows;
                });
                break;
            case "history-changed-by-unknown":
                EditHistory(folder, x.Ended, rows =>
                {
                    Only(rows, 2)["changedBy"] = Guid.NewGuid().ToString("D");
                    return rows;
                });
                break;
            case "history-to-unknown-staff":
                EditHistory(folder, x.Ended, rows =>
                {
                    var unknown = Guid.NewGuid().ToString("D");
                    Only(rows, 1)["toStaffId"] = unknown;
                    Only(rows, 2)["fromStaffId"] = unknown;
                    return rows;
                });
                break;
            case "history-of-unknown-enrollment":
                EditHistory(folder, x.Other, rows =>
                {
                    var stray = rows[0].DeepClone().AsObject();
                    stray["id"] = Guid.NewGuid().ToString("D");
                    stray["enrollmentId"] = Guid.NewGuid().ToString("D");
                    return [.. rows, stray];
                });
                break;
            default: throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    [Theory]
    [InlineData("lookup-unknown")]
    [InlineData("lookup-of-another-patient")]
    [InlineData("lookup-by-another-staff")]
    [InlineData("lookup-not-readable")]
    [InlineData("lookup-used-twice")]
    [InlineData("count-negative")]
    [InlineData("count-on-not-found")]
    [InlineData("history-all-removed")]
    [InlineData("history-first-removed")]
    [InlineData("history-middle-removed")]
    [InlineData("history-last-removed")]
    [InlineData("history-chain-broken")]
    [InlineData("history-current-differs")]
    [InlineData("history-first-has-from")]
    [InlineData("history-version-beyond-enrollment")]
    [InlineData("history-changed-by-clerk")]
    [InlineData("history-changed-by-unknown")]
    [InlineData("history-to-unknown-staff")]
    [InlineData("history-of-unknown-enrollment")]
    [Trait("Hazard", "HZ-313")]
    [Trait("Hazard", "HZ-001")]
    public async Task EN17_import_refuses_a_tampered_folder_as_a_whole_without_printing_values(string kind)
    {
        var x = await SceneAsync();
        var folder = await ExportOkAsync(x.C.Tenant);
        var target = await NewTargetAsync(Sources);
        var tampered = Clone(folder);
        Tamper(kind, tampered, x);

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.NotEqual(0, exit);
        Assert.Contains("取り込みを拒みました", output, StringComparison.Ordinal);
        Assert.Contains("規則 ", output, StringComparison.Ordinal);
        foreach (var fragment in new[] { "violates", "23503", "23505", "23514", "ZC0", "架空　登録", x.C.Staff.StaffId.ToString("D"), x.C.ClerkStaff.StaffId.ToString("D"), x.Ended.ToString("D"), x.Reenrolled.ToString("D"), x.Other.ToString("D") })
            Assert.DoesNotContain(fragment, output, StringComparison.Ordinal);
        foreach (var table in new[] { "enrollment", "source_patient_lookup", "enrollment_primary_staff_change" })
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM care.{table}"));

        // 対照：細工していない書き出しは入る。職員の確かめ（(A)）は医療機関の行を作った後に DB と照らすので、そこで拒まれた取り込み先には無効の医療機関が残り、
        // もう一度の取り込みは tenant.already_exists になる（tenant-export.md 6.2。この変更の前からの決まり）。そのため新しい取り込み先で確かめる。
        await ImportOkAsync(await NewTargetAsync(Sources), folder);
    }

    // ======================= 前からある登録・前の版 =======================

    /// <summary>この変更より前からある登録（確かめの ID がなく、履歴もない・途中から持つ）は、今までどおり取り込める。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EN17_enrollments_from_before_this_change_without_a_lookup_and_with_no_or_partial_history_can_be_imported(bool changedLater)
    {
        var x = await SceneAsync();
        await ExecAsync(Root.Database, """
            BEGIN;
            SET LOCAL session_replication_role = replica;
            DELETE FROM care.enrollment_primary_staff_change WHERE enrollment_id = @e;
            UPDATE care.enrollment SET confirmed_lookup_id = NULL, primary_staff_id = @s WHERE id = @e;
            COMMIT;
            """, ("e", x.Other), ("s", x.C.Staff.StaffId));
        if (changedLater) await ChangePrimaryAsync(x.C, x.Second, x.Other, 1, null); // 最初の行は版2で、前の値を持つ
        var target = await NewTargetAsync(Sources);

        await ImportOkAsync(target, await ExportOkAsync(x.C.Tenant));

        Assert.Equal(changedLater ? 1 : 0, await CountAsync(target.Database, "SELECT count(*) FROM care.enrollment_primary_staff_change WHERE enrollment_id = @e", ("e", x.Other)));
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM care.enrollment WHERE id = @e AND confirmed_lookup_id IS NULL", ("e", x.Other)));
    }

    /// <summary>版31の書き出し（足した列も表もない）は、列を null、履歴を0件として読む。</summary>
    [Fact]
    public async Task EN17_folder_written_in_the_previous_format_can_still_be_imported()
    {
        var x = await SceneAsync();
        var folder = await ExportOkAsync(x.C.Tenant);
        Issue345FormatVersionTests.MakeVersion32(folder); // 後の版で足した文書のファイル（#550、版34）と列（#561、版33）を先に除き、台帳の登録の列とファイルだけの違いにする
        Rewrite(folder, EnrollmentFile, rows =>
        {
            foreach (var row in rows) Assert.True(row.Remove("confirmedLookupId"));
            return rows;
        });
        Rewrite(folder, LookupFile, rows =>
        {
            foreach (var row in rows)
                foreach (var field in CountFields) Assert.True(row.Remove(field));
            return rows;
        });
        File.Delete(Path.Combine(folder, HistoryFile));
        RewriteManifest(folder, manifest =>
        {
            manifest["formatVersion"] = VersionBefore;
            var files = manifest["files"]!.AsArray();
            files.Remove(files.Single(f => (string?)f!["path"] == HistoryFile));
        });
        var target = await NewTargetAsync(Sources);

        await ImportOkAsync(target, folder);

        Assert.Equal(3, await CountAsync(target.Database, "SELECT count(*) FROM care.enrollment WHERE confirmed_lookup_id IS NULL"));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM care.enrollment_primary_staff_change"));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM care.source_patient_lookup WHERE same_kana_count IS NOT NULL"));
    }
}
