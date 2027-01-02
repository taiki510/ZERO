using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// アプリと DB の時計がずれていても、正しい書き出しを取り込める（#1634、#337、リスクA）の受入試験。実装前の受入テスト（qa が実装より先に書いた）。
/// 設計メモ docs/specs/tenant-import-retry.md 7節と、9.2節の IR-7・IR-8・IR-13、チケット #1634 の「実装への申し送り」R1。
/// 時計のずれは、IR-7 だけ実際の操作（進めた・遅らせたアプリの時計）で作り、ほかは書き出しの日時を書き換えて、幅の端をマイクロ秒まで決めて作る。
/// 推測した点：幅で通った行の知らせは1行に行の ID と規則の符号、10分で通った行は「N 件」と規則の符号（7.3節。文そのものは照らさない）。
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "1634")]
public sealed partial class Issue1634ClockToleranceTests : Issue1634ImportRetryTestBase
{
    private const string NotHeld = "role.not_held_at_time";
    private const string PreinterviewMismatch = "records.preinterview_profession_mismatch";
    private const string QuestionnaireMismatch = "reception.questionnaire_profession_mismatch";
    private const string VerifiedOnAfterRecorded = "patients.insurance_verified_on_after_recorded";
    private const string VerificationFile = "patients/insurance_verification.ndjson";
    private const string PreinterviewFile = "records/preinterview_version.ndjson";
    private const string QuestionnaireFile = "reception/questionnaire_confirmation.ndjson";

    [GeneratedRegex(@"(?<![0-9])1 ?件")]
    private static partial Regex OneRow();

    private static async Task<JsonNode> OkAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.RequestUri}：{(int)response.StatusCode} {text}");
            return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text)!;
        }
    }

    // ---- 取り込みの結果の照らし ----

    /// <summary>拒まれた。符号が出て、幅を広げれば通るときだけ案内が出る。何も書かれない。</summary>
    private static async Task AssertRefusedAsync(TargetSite target, string folder, string minutes, string rule, bool guidance, string because)
    {
        var before = await WholeDatabaseAsync(target.Database);
        var earlier = (await EventsAsync(target.Database)).Count;
        var (exit, output) = await ImportWithToleranceAsync(target, folder, minutes);
        Assert.True(exit == 1, $"{because}（幅 {minutes}）：終了コードが {exit}：{output}");
        Assert.Contains(rule, output, StringComparison.Ordinal);
        Assert.True(guidance == output.Contains(WidenGuidance, StringComparison.Ordinal), $"{because}（幅 {minutes}）：幅を広げる案内が{(guidance ? "出ない" : "出た")}：{output}");
        AssertNothingChanged(before, await WholeDatabaseAsync(target.Database), because);
        AssertOneImport([.. (await EventsAsync(target.Database)).Skip(earlier)], folder, Guid.Parse((string)ManifestOf(folder)["tenant"]!["id"]!), "failed", rule, int.Parse(minutes, CultureInfo.InvariantCulture));
    }

    /// <summary>既定の幅（指定なし）で拒まれ、<paramref name="wide"/> 分なら入る。広げて通った行は行の ID と符号で知らせ、幅を記録と監査に残す。</summary>
    private static async Task AssertNeedsWideningAsync(TargetSite target, Guid tenant, string folder, string wide, string rule, string rowId, string because)
    {
        var (exit, refused) = await ImportAsync(target, folder);
        Assert.True(exit == 1, $"{because}：既定の幅で {exit}：{refused}");
        Assert.Contains(rule, refused, StringComparison.Ordinal);
        Assert.Contains(WidenGuidance, refused, StringComparison.Ordinal);
        Assert.Null(await StatusAsync(target.Database, tenant));

        var (again, output) = await ImportWithToleranceAsync(target, folder, wide);
        Assert.True(again == 0, $"{because}（幅 {wide}）：{output}");
        Assert.Contains(output.Split('\n'), line => line.Contains(rowId, StringComparison.Ordinal) && line.Contains(rule, StringComparison.Ordinal));
        Assert.Matches(new Regex($@"(?<![0-9]){wide}\s*分"), output); // 10を超えたことを、成功の出力にも出す
        AssertOneImport([.. (await EventsAsync(target.Database)).Skip(2)], folder, tenant, "succeeded", tolerance: int.Parse(wide, CultureInfo.InvariantCulture));
        var audit = await AuditEntriesAsync(target.Database, tenant);
        Assert.Equal(2, audit.Count);
        Assert.StartsWith("1|tenant_import|", audit[0], StringComparison.Ordinal);
        Assert.StartsWith("2|tenant_import.clock_tolerance_widened|", audit[1], StringComparison.Ordinal);
        Assert.EndsWith("|" + ExportIdOf(folder).ToString("D"), audit[1], StringComparison.Ordinal);
    }

    /// <summary>既定の幅で入る。幅がなければ拒んだ行は、件数と符号だけを知らせ、行の ID は出さない。幅を広げた監査の行は積まない。</summary>
    private static async Task AssertPassesByDefaultAsync(TargetSite target, Guid tenant, string folder, string rule, string rowId, string because)
    {
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit == 0, $"{because}：{output}");
        Assert.Contains(output.Split('\n'), line => OneRow().IsMatch(line) && line.Contains(rule, StringComparison.Ordinal));
        Assert.DoesNotContain(rowId, output, StringComparison.Ordinal);
        Assert.DoesNotContain(WidenGuidance, output, StringComparison.Ordinal);
        AssertOneImport(await EventsAsync(target.Database), folder, tenant, "succeeded");
        Assert.StartsWith("1|tenant_import|", Assert.Single(await AuditEntriesAsync(target.Database, tenant)), StringComparison.Ordinal);
    }

    // ======================= IR-7：実際にずれた時計 =======================

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    [InlineData(5)]
    [InlineData(-5)]
    public async Task IR7_an_export_made_while_the_application_clock_was_five_minutes_off_is_imported(int minutes)
    {
        // 試験のアプリの時計を、DB の時計（実際の時刻）から5分ずらす
        Clock.Advance(DateTimeOffset.UtcNow.AddMinutes(minutes) - Clock.GetUtcNow());
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoginStaffAsync(tenant, "test-admin-01", "試験 管理者一", Role.Admin);
        if (minutes > 0)
        {
            // 進んでいる：事務の職種を足した変更が5分先と残り、その直後の登録が「持つ前」に見える
            var staff = await CreateStaffAsync(tenant, "test-user-01", "架空 事務一", Role.Dietitian);
            await PutRolesAsync(admin, staff.StaffId, "事務に変える（試験）", Role.Clerk);
            var clerk = NewBrowser();
            Assert.Equal(HttpStatusCode.OK, (await clerk.LoginAsync(staff.User, Clock.GetUtcNow())).StatusCode);
            _ = await RegisterOkAsync(clerk, Person(1));
        }
        else
        {
            // 遅れている：登録の直後に職種を外した変更が5分前と残り、登録が「外した後」に見える
            var (clerk, staff) = await LoginStaffAsync(tenant, "test-user-01", "架空 事務一", Role.Clerk);
            _ = await RegisterOkAsync(clerk, Person(1));
            await PutRolesAsync(admin, staff.StaffId, "事務を外す（試験）", Role.Dietitian);
        }

        var folder = await ExportOkAsync(tenant);
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit == 0, $"時計が {minutes} 分ずれた環境の正しい書き出しを拒んだ：{output}");
        await AssertImportedAsync(target, tenant.Id);
    }

    // ======================= IR-8：幅の端 =======================

    /// <summary>
    /// 軽い場面：事務1が患者と保険を記録し、事務2は保険の確かめを1件だけ記録する（時点の職種を照らす行が1つだけの職員）。管理者は2人で、管理者1が医療機関の情報を1件記録する。
    /// </summary>
    private sealed record Light(TestTenant Tenant, Guid Admin1, Guid Admin2, Guid Checker, string Verification, string Folder);

    private async Task<Light> SeedVerificationAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin1, admin1Staff) = await LoginStaffAsync(tenant, "test-admin-01", "試験 管理者一", Role.Admin);
        var admin2 = await CreateStaffAsync(tenant, "test-admin-02", "試験 管理者二", Role.Admin);
        var (clerk, _) = await LoginStaffAsync(tenant, "test-user-01", "架空 事務一", Role.Clerk);
        var (checker, checkerStaff) = await LoginStaffAsync(tenant, "test-user-02", "架空 事務二", Role.Clerk);
        var patient = (await RegisterOkAsync(clerk, Person(1))).Id;
        var insurance = await OkAsync(await clerk.PostAsync($"{Api}/{patient}/insurances", new JsonObject
        {
            ["patientId"] = patient, ["requestId"] = Guid.NewGuid().ToString(), ["kind"] = "medical", ["insurerNumber"] = "06000118", ["insuredSymbol"] = "カクウ３",
            ["insuredNumber"] = "3101", ["insuredBranch"] = "00", ["insuredRelationship"] = "insured", ["validFrom"] = "2026-04-01", ["validTo"] = null,
        }));
        var today = DateOnly.FromDateTime(Clock.GetUtcNow().UtcDateTime.AddHours(9));
        await OkAsync(await checker.PostAsync($"{Api}/{patient}/insurances/{(string)insurance["insuranceId"]!}/verifications", new JsonObject
        {
            ["patientId"] = patient, ["requestId"] = Guid.NewGuid().ToString(), ["verifiedOn"] = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["method"] = "online_qualification",
        }));
        await OkAsync(await admin1.PostAsync("/api/facility-profile/versions", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["expectedVersion"] = 0, ["name"] = "架空第一クリニック", ["address"] = "架空県架空市1-1", ["prefectureCode"] = "13",
            ["institutionCode"] = "1234567", ["phone"] = "000-0000-0000",
        }));
        var folder = await ExportOkAsync(tenant);
        return new(tenant, admin1Staff.StaffId, admin2.StaffId, checkerStaff.StaffId, (string)Assert.Single(RowsOf(folder, VerificationFile))["id"]!, folder);
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    [InlineData(true)]  // 行の後に職種を得た（アプリの時計が進んでいた）
    [InlineData(false)] // 行の前に職種を失った（アプリの時計が遅れていた）
    public async Task IR8_a_role_change_exactly_ten_minutes_away_passes_and_one_microsecond_more_needs_a_wider_tolerance(bool gained)
    {
        var s = await SeedVerificationAsync();
        var at = Parse(RowsOf(s.Folder, VerificationFile)[0]["recordedAt"]);
        string FolderWith(TimeSpan distance)
        {
            var folder = Clone(s.Folder);
            if (gained)
            {
                AddRoleHistory(folder, s.Checker, s.Admin1, (at + distance, ["dietitian"]));
            }
            else
            {
                SetCurrentRoles(folder, s.Checker, "dietitian");
                AddRoleHistory(folder, s.Checker, s.Admin1, (at - distance, ["clerk"]));
            }

            return folder;
        }

        var ten = TimeSpan.FromMinutes(10);
        await AssertPassesByDefaultAsync(await NewTargetAsync(), s.Tenant.Id, FolderWith(ten), NotHeld, s.Verification, "ちょうど10分");
        await AssertNeedsWideningAsync(await NewTargetAsync(), s.Tenant.Id, FolderWith(ten + Microsecond), "11", NotHeld, s.Verification, "10分より1マイクロ秒先");
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    [Trait("Req", "NFR-015")]
    public async Task IR8_someone_who_never_held_the_role_is_refused_at_any_tolerance_without_the_guidance()
    {
        var s = await SeedVerificationAsync();
        var target = await NewTargetAsync();
        var never = Clone(s.Folder);
        Rewrite(never, VerificationFile, rows => { rows[0]["recordedBy"] = s.Admin2.ToString(); return rows; });
        var unknown = Clone(s.Folder);
        Rewrite(unknown, VerificationFile, rows => { rows[0]["recordedBy"] = Guid.NewGuid().ToString(); return rows; });
        // 職種を持つようになったのが最大の幅より先：1440分でも通らないので、案内しない
        var beyond = Clone(s.Folder);
        AddRoleHistory(beyond, s.Checker, s.Admin1, (Parse(RowsOf(beyond, VerificationFile)[0]["recordedAt"]).AddMinutes(1440) + Microsecond, ["dietitian"]));

        foreach (var minutes in new[] { "10", "1440" })
        {
            await AssertRefusedAsync(target, never, minutes, NotHeld, guidance: false, "一度も職種を持たない職員");
            await AssertRefusedAsync(target, unknown, minutes, "reference.missing", guidance: false, "いない職員");
            await AssertRefusedAsync(target, beyond, minutes, NotHeld, guidance: false, "1440分より先");
        }
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    [InlineData("9")]
    [InlineData("1441")]
    [InlineData("-10")]
    [InlineData("10.5")]
    [InlineData("abc")]
    [InlineData(null)]
    public async Task IR8_a_tolerance_outside_the_allowed_range_is_refused_without_writing_anything(string? minutes)
    {
        var (tenant, _, _, _, _) = await SeedLightAsync();
        var folder = await ExportOkAsync(tenant);
        var target = await NewTargetAsync();
        var before = await WholeDatabaseAsync(target.Database);

        var (exit, _) = minutes is null
            ? await RunWithSettingsAsync(target.Database, target.Settings, "", "--import-tenant", folder, "--clock-tolerance-minutes")
            : await ImportWithToleranceAsync(target, folder, minutes);

        Assert.NotEqual(0, exit);
        AssertNothingChanged(before, await WholeDatabaseAsync(target.Database), minutes ?? "値なし");
        Assert.Empty(await EventsAsync(target.Database));
        var (ok, output) = await ImportWithToleranceAsync(target, folder, "1440"); // 範囲の中なら、同じ形の指定で入る（断った理由が、範囲の外だったこと）
        Assert.True(ok == 0, output);
        AssertOneImport(await EventsAsync(target.Database), folder, tenant.Id, "succeeded", tolerance: 1440);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    public async Task IR8_the_day_an_insurance_was_checked_may_be_the_next_day_only_within_the_tolerance_of_midnight()
    {
        var s = await SeedVerificationAsync();
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(9)).AddDays(-1);
        string FolderWith(TimeSpan timeInJapan, int daysAfter)
        {
            var folder = Clone(s.Folder);
            Rewrite(folder, VerificationFile, rows =>
            {
                rows[0]["recordedAt"] = Format(DateTime.SpecifyKind(day.ToDateTime(TimeOnly.MinValue) + timeInJapan - TimeSpan.FromHours(9), DateTimeKind.Utc));
                rows[0]["verifiedOn"] = day.AddDays(daysAfter).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                return rows;
            });
            return folder;
        }

        var edge = new TimeSpan(23, 50, 0);
        await AssertPassesByDefaultAsync(await NewTargetAsync(), s.Tenant.Id, FolderWith(edge, 1), VerifiedOnAfterRecorded, s.Verification, "23:50 に、確かめた日が翌日");
        await AssertPassesByDefaultAsync(await NewTargetAsync(), s.Tenant.Id, FolderWith(new(23, 57, 0), 1), VerifiedOnAfterRecorded, s.Verification, "23:57 に、確かめた日が翌日（IR-7）");
        await AssertNeedsWideningAsync(await NewTargetAsync(), s.Tenant.Id, FolderWith(edge - Microsecond, 1), "11", VerifiedOnAfterRecorded, s.Verification, "23:50 の1マイクロ秒前");

        var target = await NewTargetAsync();
        foreach (var minutes in new[] { "10", "1440" })
            await AssertRefusedAsync(target, FolderWith(edge, 2), minutes, VerifiedOnAfterRecorded, guidance: false, "確かめた日が2日先");
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    public async Task IR8_the_version_of_the_clinic_profile_uses_the_same_tolerance()
    {
        var s = await SeedVerificationAsync();
        var at = Parse(Assert.Single(RowsOf(s.Folder, "access/facility_profile_version.ndjson"))["recordedAt"]);
        string FolderWith(TimeSpan distance)
        {
            var folder = Clone(s.Folder);
            AddRoleHistory(folder, s.Admin1, s.Admin2, (at + distance, ["clerk"]));
            return folder;
        }

        var (exit, output) = await ImportAsync(await NewTargetAsync(), FolderWith(TimeSpan.FromMinutes(5)));
        Assert.True(exit == 0, output);

        var target = await NewTargetAsync();
        var (refused, refusal) = await ImportAsync(target, FolderWith(TimeSpan.FromMinutes(10) + Microsecond));
        Assert.Equal(1, refused);
        Assert.Contains(WidenGuidance, refusal, StringComparison.Ordinal);
        Assert.Null(await StatusAsync(target.Database, s.Tenant.Id));
        (exit, output) = await ImportWithToleranceAsync(target, FolderWith(TimeSpan.FromMinutes(10) + Microsecond), "11");
        Assert.True(exit == 0, output);
    }

    // ======================= IR-13：記録した職種の照合（予診と問診） =======================

    public enum Kind { Preinterview, Questionnaire }

    /// <summary>予診の版か問診の確かめを1件だけ記録した職員と、その行。</summary>
    private sealed record Recorded(TestTenant Tenant, Guid Admin, Guid Staff, string File, string Field, string RowId, DateTime At, string Rule, string Folder);

    private async Task<Recorded> SeedRecordedAsync(Kind kind, string role)
    {
        var s = await SetUpReceptionAsync();
        var (admin, adminStaff) = await LoginStaffAsync(s.Tenant, "test-admin-01", "試験 管理者一", Role.Admin);
        var (recorder, staff) = await LoginStaffAsync(s.Tenant, "test-user-21", "架空 記録者", role switch { "nurse" => Role.Nurse, "physician" => Role.Physician, _ => Role.Clerk });
        var patient = (await RegisterOkAsync(s.Clerk, Person(1))).Id;
        var encounter = await CreateOkAsync(s.Clerk, CreateBody(patient, s));
        if (kind == Kind.Preinterview)
        {
            await OkAsync(await recorder.PostAsync($"{Enc}/{encounter}/preinterviews", new JsonObject
            {
                ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patient, ["measuredAt"] = (await GetEncounterAsync(s.Clerk, encounter))["acceptedAt"]!.DeepClone(),
                ["measurements"] = new JsonArray(), ["interview"] = "低血糖の症状はなし（架空）",
            }));
        }
        else
        {
            await OkAsync(await admin.PostAsync("/api/admin/questionnaire-items/standard", new JsonObject()));
            var item = (string)(await OkAsync(await admin.GetAsync("/api/questionnaire-items")))["items"]!.AsArray().First(i => (string?)i!["standardKind"] == "chief_complaint")!["itemId"]!;
            JsonObject Body(int expected) => new() { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patient, ["encounterId"] = encounter, ["expectedChangeNumber"] = expected };
            var questionnaire = (string)(await OkAsync(await s.Clerk.PostAsync($"{Enc}/{encounter}/questionnaires",
                new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patient })))["questionnaireId"]!;
            var entry = Body(1);
            entry["answers"] = new JsonArray(new JsonObject { ["itemId"] = item, ["text"] = "架空の主訴" });
            var entered = await OkAsync(await s.Clerk.PostAsync($"/api/questionnaires/{questionnaire}/entries", entry));
            await OkAsync(await recorder.PostAsync($"/api/questionnaires/{questionnaire}/confirmations", Body((int)entered["changeNumber"]!)));
        }

        var folder = await ExportOkAsync(s.Tenant);
        var (file, field, time, by, rule) = kind == Kind.Preinterview
            ? (PreinterviewFile, "recordedProfession", "recordedAt", "recordedBy", PreinterviewMismatch)
            : (QuestionnaireFile, "confirmedProfession", "confirmedAt", "confirmedBy", QuestionnaireMismatch);
        var row = Assert.Single(RowsOf(folder, file));
        Assert.Equal(role, (string?)row[field]);
        Assert.Equal(staff.StaffId.ToString(), (string?)row[by]);
        return new(s.Tenant, adminStaff.StaffId, staff.StaffId, file, field, (string)row["id"]!, Parse(row[time]), rule, folder);
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    // 記録した職種と、1分だけずれて見える別の職種。職種を1つに合わせて優先の高い方に寄せる作りだと、後ろの2つの組（医師・事務が記録した行）を必ず拒む
    [InlineData(Kind.Preinterview, "nurse", "physician")]
    [InlineData(Kind.Preinterview, "physician", "nurse")]
    [InlineData(Kind.Questionnaire, "nurse", "clerk")]
    [InlineData(Kind.Questionnaire, "clerk", "nurse")]
    public async Task IR13_a_record_made_around_a_role_change_keeps_its_recorded_profession_at_the_default_and_at_the_largest_tolerance(Kind kind, string recorded, string other)
    {
        var r = await SeedRecordedAsync(kind, recorded);
        var minute = TimeSpan.FromMinutes(1);
        var gained = Clone(r.Folder); // 変更が行の1分後に見える：行の時点の職種は other
        AddRoleHistory(gained, r.Staff, r.Admin, (r.At + minute, [other]));
        var lost = Clone(r.Folder);   // 変更が行の1分前に見える：行の時点の職種は other
        SetCurrentRoles(lost, r.Staff, other);
        AddRoleHistory(lost, r.Staff, r.Admin, (r.At - minute, [recorded]));
        var before = Clone(r.Folder); // ずれのない変更の直後・直前の行：幅を足したために拒まれてはならない
        AddRoleHistory(before, r.Staff, r.Admin, (r.At - minute, [other]));
        var after = Clone(r.Folder);
        SetCurrentRoles(after, r.Staff, other);
        AddRoleHistory(after, r.Staff, r.Admin, (r.At + minute, [recorded]));

        foreach (var (name, folder) in new[] { ("1分後に得た", gained), ("1分前に失った", lost), ("得た1分後", before), ("失う1分前", after) })
        {
            foreach (var minutes in new[] { "10", "1440" })
            {
                var target = await NewTargetAsync();
                var (exit, output) = await ImportWithToleranceAsync(target, folder, minutes);
                Assert.True(exit == 0, $"{name}（幅 {minutes}）：{output}");
                Assert.Equal((string?)RowsOf(folder, r.File)[0][r.Field], recorded); // 前提：行の職種は変えていない
                Assert.Equal([recorded], await TextsAsync(target.Database, kind == Kind.Preinterview
                    ? "SELECT recorded_profession FROM records.preinterview_version WHERE tenant_id = @t" : "SELECT confirmed_profession FROM reception.questionnaire_confirmation WHERE tenant_id = @t", ("t", r.Tenant.Id)));
            }
        }
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    [Trait("Req", "NFR-015")]
    [InlineData(Kind.Preinterview, "nurse", "physician", "dietitian")]
    [InlineData(Kind.Questionnaire, "nurse", "clerk", "physician")]
    public async Task IR13_a_profession_held_by_no_allowed_role_set_around_the_record_is_refused_even_at_the_largest_tolerance(Kind kind, string recorded, string other, string forged)
    {
        var r = await SeedRecordedAsync(kind, recorded);
        var target = await NewTargetAsync();
        void Forge(string folder) => Rewrite(folder, r.File, rows => { rows[0][r.Field] = forged; return rows; });

        // 幅の中のどの組も持っていない職種
        var notHeld = Clone(r.Folder);
        AddRoleHistory(notHeld, r.Staff, r.Admin, (r.At.AddMinutes(1), [other]));
        Forge(notHeld);
        // 管理者の職種だけの間がある職員：その組から「どれでもなければ」の職種（予診は管理栄養士、問診は医師）が決まってはならない
        var onlyAdmin = Clone(r.Folder);
        AddRoleHistory(onlyAdmin, r.Staff, r.Admin, (r.At.AddMinutes(-2), [recorded]), (r.At.AddMinutes(2), ["admin"]));
        Forge(onlyAdmin);

        foreach (var (name, folder) in new[] { ("幅の中で持っていない職種", notHeld), ("管理者だけの間がある", onlyAdmin) })
            foreach (var minutes in new[] { "10", "1440" })
                await AssertRefusedAsync(target, folder, minutes, r.Rule, guidance: false, name);
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    [InlineData(Kind.Preinterview, "nurse", "physician")]
    [InlineData(Kind.Questionnaire, "nurse", "clerk")]
    public async Task IR13_R1_a_row_whose_profession_alone_matches_only_by_the_tolerance_is_announced_and_guided(Kind kind, string recorded, string now)
    {
        // 申し送り R1：今の職種でも操作はできる（操作の確かめは幅に関係なく通る）が、記録した職種だけが変更の前のもの
        var r = await SeedRecordedAsync(kind, recorded);
        string FolderWith(TimeSpan before)
        {
            var folder = Clone(r.Folder);
            SetCurrentRoles(folder, r.Staff, now);
            AddRoleHistory(folder, r.Staff, r.Admin, (r.At - before, [recorded]));
            return folder;
        }

        await AssertPassesByDefaultAsync(await NewTargetAsync(), r.Tenant.Id, FolderWith(TimeSpan.FromMinutes(5)), r.Rule, r.RowId, "5分前に変わった");
        await AssertNeedsWideningAsync(await NewTargetAsync(), r.Tenant.Id, FolderWith(TimeSpan.FromMinutes(15)), "20", r.Rule, r.RowId, "15分前に変わった");
    }
}

/// <summary>IR-13 の、検査結果への対応（担当の職種か医師か。組ごとに今の規則を当てる。7.2節の2行目）。場面は #949 の共通部分を使う。</summary>
[Trait("Issue", "1634")]
public sealed class Issue1634FollowUpClockToleranceTests : Issue949FollowUpExportTestBase
{
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    public async Task IR13_a_lab_followup_handled_just_before_the_recorded_role_change_is_imported_and_one_beyond_the_tolerance_is_refused()
    {
        var x = await SeedFxAsync();
        var original = await ExportOkAsync(x.G.S.Tenant);
        var nurse = x.G.NurseStaff.StaffId.ToString();
        var times = RowsOf(original, CorrectionAckFile).Where(r => (string?)r["ackedBy"] == nurse).Select(r => Issue1634Times.Parse(r["ackedAt"]!)).ToList();
        Assert.NotEmpty(times); // 看護師が担当の対応の、訂正の確かめ
        string FolderWith(TimeSpan after)
        {
            // 看護師の職種を得た変更が、記録の後に見える。記録の時点の組は医事職員で、担当の職種（看護師）でも医師でもない
            var folder = Clone(original);
            Issue1634ImportRetryTestBase.AddRoleHistory(folder, x.G.NurseStaff.StaffId, x.G.AdminOnly.StaffId, (times.Max() + after, ["clerk"]));
            return folder;
        }

        var target = await NewTargetAsync();
        var (refused, refusal) = await ImportAsync(target, FolderWith(TimeSpan.FromMinutes(30)));
        Assert.Equal(1, refused);
        Assert.Contains(Role_, refusal, StringComparison.Ordinal);
        Assert.Contains("幅を広げて取り込めます", refusal, StringComparison.Ordinal);

        var (exit, output) = await ImportAsync(target, FolderWith(TimeSpan.FromMinutes(3)));
        Assert.True(exit == 0, output);
        var (expected, actual) = (await FollowUpSnapshotAsync(Root.Database, x.G.Tenant), await FollowUpSnapshotAsync(target.Database, x.G.Tenant));
        AssertSnapshotsEqual(expected, actual);
    }
}

file static class Issue1634Times
{
    public static DateTime Parse(JsonNode value) =>
        DateTime.ParseExact((string)value!, "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
}
