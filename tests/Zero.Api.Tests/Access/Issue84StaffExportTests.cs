using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 一覧の CSV と、管理者権限の一覧（#84 の実装E。docs/specs/staff-administration.md 10.2・10.3・13節、SA-50・51、NFR-007 の3、NFR-010 の2・3）。実装前の受入テスト。
/// </summary>
[Trait("Issue", "84")]
public sealed class Issue84StaffExportTests : Issue84DirectoryTestBase
{
    // ---- CSV（10.2） ----

    [Fact]
    [Trait("Req", "SA-50")]
    [Trait("Req", "NFR-007-3")]
    public async Task SA50_the_csv_has_everyone_with_affiliation_roles_operations_last_login_and_usage()
    {
        var w = await ClinicAsync();
        var gone = await CreateStaffAsync(w.Tenant, "test-clerk-01", "架空 事務一", Role.Clerk, Role.Dietitian);
        await DisableOkAsync(w.A, gone);
        await SuspendOkAsync(w.A, w.Nurse);
        Clock.Advance(TimeSpan.FromHours(6) + TimeSpan.FromMinutes(5)); // 協定世界時の 15:05 は、日本では次の日
        var doctor = await LoginAgainOkAsync(w.Doctor.User);
        var a = await LoginAgainOkAsync(w.AStaff.User);

        var csv = await StrictCsv.ReadAsync(a, StaffDirectoryApi.Export);

        Assert.Equal(6, csv.Rows.Count);
        var (doctorRow, goneRow, nurseRow) = (csv.RowOf(w.Doctor.User.UserId), csv.RowOf(gone.User.UserId), csv.RowOf(w.Nurse.User.UserId));
        Assert.Equal((w.Doctor.User.DisplayName, "医師", "有効", "2026/12/03 00:05"), (doctorRow["氏名"], doctorRow["職種"], doctorRow["利用"], doctorRow["最終ログイン"]));
        Assert.Equal((gone.User.DisplayName, "無効", ""), (goneRow["氏名"], goneRow["利用"], goneRow["最終ログイン"]));
        Assert.Equal(["医事職員", "管理栄養士"], goneRow["職種"].Split('・').Order(StringComparer.Ordinal));
        Assert.Equal(("看護師", "利用停止中"), (nurseRow["職種"], nurseRow["利用"]));
        Assert.Equal("管理者", csv.RowOf(w.AStaff.User.UserId)["職種"]);
        Assert.All(csv.Rows, r => Assert.Contains(w.Tenant.DisplayName, r["医療機関"], StringComparison.Ordinal));
        Assert.NotEqual("", doctorRow["できる操作"]);
        Assert.NotEqual(doctorRow["できる操作"], csv.RowOf(w.AStaff.User.UserId)["できる操作"]); // 値の形は SA50_the_operations_in_the_csv_…
        var preamble = string.Join('\n', csv.Preamble);
        foreach (var value in new[] { w.Tenant.Code, w.Tenant.DisplayName, w.AStaff.User.UserId, w.AStaff.User.DisplayName, "2026/12/03 00:0" }) Assert.Contains(value, preamble, StringComparison.Ordinal);
        Assert.DoesNotContain(csv.Header, h => h.Contains("ログイン中", StringComparison.Ordinal)); // 今ログイン中かは出さない
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(doctor));
    }

    [Theory]
    [InlineData("=HYPERLINK(\"http://example.invalid\",\"試験\")", true)]
    [InlineData("+81-00 試験", true)]
    [InlineData("-試験 太郎", true)]
    [InlineData("@SUM(1+1)", true)]
    [InlineData("\t=1+1", true)]
    [InlineData("\n=1+1", true)]
    [InlineData("\r=1+1", true)]
    [InlineData("試験 \"太郎\", 三世", false)]
    [InlineData("試験\n太郎", false)]
    [InlineData("試験 = 太郎", false)]
    [Trait("Req", "SA-50")]
    public async Task SA50_the_csv_makes_every_value_harmless_to_a_spreadsheet_and_keeps_the_text(string name, bool prefixed)
    {
        // 氏名は職員が決める。登録の口が断る文字も、取り込みからは入る。運用者の道は前後の空白（タブ・改行を含む）を落とすので、
        // 取り込んだ氏名と同じ形になるように DB へ直接書く（医療機関の名前は、どの道でも前後の空白が入らない）
        var tenant = await CreateTenantAsync("kakuu-84", name);
        var admin = await CreateStaffAsync(tenant, "test-admin-01", name, Role.Admin);
        Assert.Equal(1, await StaffUsage.ExecAsync(Root, "UPDATE access.user_account SET display_name = @n WHERE id = @u", ("n", name), ("u", await UserIdOf(admin))));
        var a = await LoginAgainOkAsync(admin.User);
        var expected = prefixed ? "'" + name : name;

        foreach (var path in new[] { StaffDirectoryApi.Export, StaffDirectoryApi.PrivilegesExport })
        {
            var csv = await StrictCsv.ReadAsync(a, path); // 引用符と区切りの外れは、ここで落ちる
            Assert.Equal(expected, csv.Rows.First(r => r["利用者ID"] == admin.User.UserId)["氏名"]);
            Assert.All(csv.Records.SelectMany(r => r), v => Assert.False(v.Length > 0 && "=+-@\t\r\n".Contains(v[0], StringComparison.Ordinal), $"{path} に、式として読まれる値がある"));
        }
    }

    [Fact]
    [Trait("Req", "SA-50")]
    [Trait("Req", "NFR-007-3")]
    public async Task SA50_the_operations_in_the_csv_are_words_with_codes_the_same_set_as_the_list_and_every_operation_has_its_own_words()
    {
        var w = await ClinicAsync();
        await CreateStaffAsync(w.Tenant, "test-doctor-02", "架空 院長", Role.Physician, Role.Admin);
        await CreateStaffAsync(w.Tenant, "test-dietitian-01", "架空 栄養一", Role.Dietitian);
        await CreateStaffAsync(w.Tenant, "test-clerk-01", "架空 事務一", Role.Clerk);
        await CreateStaffAsync(w.Tenant, "test-nobody-01", "架空 職種なし");
        string[] settings = // 既定では誰もできない操作も、CSV に出るようにする
        [
            "staff.patient_registration_roles", "staff.prescription_print_roles", "staff.delegated_entry.record", "staff.delegated_entry.prescription", "staff.delegated_entry.lab_order",
            "staff.delegated_entry.procedure",
        ];
        foreach (var key in settings)
        {
            using var set = await PutSettingAsync(w.A, key, NurseNames);
            Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        }

        var list = await ListAsync(w.A);
        var csv = await StrictCsv.ReadAsync(w.A, StaffDirectoryApi.Export);

        var words = new Dictionary<string, string>(StringComparer.Ordinal);
        Assert.Equal(list["staff"]!.AsArray().Count, csv.Rows.Count);
        foreach (var row in csv.Rows)
        {
            var operations = OperationWords.ParseAll(row["できる操作"]);
            var permissions = StaffDirectoryApi.Names(StaffDirectoryApi.Row(list, row["利用者ID"])["permissions"]).Where(p => p != OperationWords.NotAnOperation);
            Assert.Equal(permissions, operations.Select(o => o.Code).Order(StringComparer.Ordinal));
            foreach (var (text, code) in operations) Assert.True(words.TryAdd(code, text) || words[code] == text, $"{code} の言葉が、行によって違う");
        }

        Assert.Equal("", csv.RowOf("test-nobody-01")["できる操作"]);
        Assert.Equal(ReadOperationDefinitions().Select(o => o.Id).Order(StringComparer.Ordinal), words.Keys.Order(StringComparer.Ordinal)); // 操作を足して言葉を忘れると、ここで落ちる
        Assert.Empty(words.GroupBy(p => p.Value, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => string.Join("・", g.Select(p => p.Key)))); // 似た操作を、同じ言葉にまとめない
    }

    // ---- 管理者権限の一覧（10.3） ----

    /// <summary>
    /// セッションの応答から作った「管理者だけの操作」。実装の表も、一覧の応答も使わない。
    /// 画面の出し分けの印（<see cref="OperationWords.NotAnOperation"/>）は操作でないので除く（一覧は PermissionTable の行から作る。10.3）。
    /// </summary>
    private async Task<string[]> AdminOnlyOperationsAsync(TestTenant tenant, Browser admin)
    {
        var others = new HashSet<string>(StringComparer.Ordinal);
        foreach (var role in new[] { Role.Physician, Role.Nurse, Role.Dietitian, Role.Clerk })
            others.UnionWith(await PermissionsAsync((await LoggedInAsync(tenant, $"test-{RoleNames.Of(role)}-61", role)).Browser));
        return [.. (await PermissionsAsync(admin)).Where(p => p != OperationWords.NotAnOperation && !others.Contains(p)).Order(StringComparer.Ordinal)];
    }

    [Fact]
    [Trait("Req", "SA-51")]
    [Trait("Req", "NFR-010-2")]
    public async Task SA51_every_operation_only_admins_can_do_is_listed_with_exactly_the_people_who_hold_it()
    {
        var w = await ClinicAsync();
        var both = await CreateStaffAsync(w.Tenant, "test-doctor-02", "架空 院長", Role.Physician, Role.Admin);
        var gone = await CreateStaffAsync(w.Tenant, "test-admin-09", "架空 管理九", Role.Admin);
        await SuspendOkAsync(w.A, w.CStaff);
        await StaffUsage.DisableByOperatorInDbAsync(Root, gone.StaffId);
        var operations = await AdminOnlyOperationsAsync(w.Tenant, w.A);
        string[] known = // 20.10節の表のうち、今ある操作
        [
            "staff.read", "staff.manage", "staff.approve", "staff.roles.update", "staff.roles.read", "user.credentials.update",
            "settings.update", "settings.read", "audit.verify", "audit.read", "billing.mapping.manage",
        ];
        Assert.Empty(known.Except(operations));

        var json = await StaffDirectoryApi.JsonAsync(w.A, StaffDirectoryApi.Privileges);

        Assert.True((bool)json["operatorsNotIncluded"]!);
        var listed = json["privileges"]!.AsArray();
        Assert.Equal(operations, listed.Select(p => (string)p!["operation"]!).Order(StringComparer.Ordinal));
        var expected = new[]
        {
            (w.AStaff, StaffUsage.Active), (w.BStaff, StaffUsage.Active), (w.CStaff, StaffUsage.Suspended), (both, StaffUsage.Active), (gone, StaffUsage.Disabled),
        }.Select(x => (x.Item1.StaffId.ToString(), x.Item1.User.UserId, x.Item1.User.DisplayName, x.Item2)).OrderBy(x => x.UserId, StringComparer.Ordinal).ToArray();
        foreach (var privilege in listed)
        {
            Assert.Equal(expected, privilege!["holders"]!.AsArray()
                .Select(h => ((string)h!["staffId"]!, (string)h["userId"]!, (string)h["displayName"]!, (string)h["usageStatus"]!)).OrderBy(x => x.Item2, StringComparer.Ordinal));
        }
    }

    [Fact]
    [Trait("Req", "SA-51")]
    [Trait("Req", "NFR-010-2")]
    public async Task SA51_the_exported_privileges_have_one_row_for_each_operation_and_holder()
    {
        var w = await ClinicAsync();
        await SuspendOkAsync(w.A, w.CStaff);
        var operations = await AdminOnlyOperationsAsync(w.Tenant, w.A);

        var csv = await StrictCsv.ReadAsync(w.A, StaffDirectoryApi.PrivilegesExport);

        var groups = csv.Rows.GroupBy(r => r["できること"], StringComparer.Ordinal).ToList();
        Assert.Equal(operations.Length, groups.Count);
        string[] holders = ["test-admin-01:有効", "test-admin-02:有効", "test-admin-03:利用停止中"];
        foreach (var group in groups) Assert.Equal(holders, group.Select(r => $"{r["利用者ID"]}:{r["利用"]}").Order(StringComparer.Ordinal));
        Assert.Contains(w.AStaff.User.DisplayName, string.Join('\n', csv.Preamble), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SA-51")]
    [Trait("Req", "NFR-010-2")]
    public async Task SA51_the_list_the_csv_and_the_staff_csv_name_each_privilege_with_the_same_words_and_code()
    {
        var w = await ClinicAsync();

        var listed = (await StaffDirectoryApi.JsonAsync(w.A, StaffDirectoryApi.Privileges))["privileges"]!.AsArray()
            .Select(p => (Words: (string)p!["operationName"]!, Code: (string)p["operation"]!)).OrderBy(p => p.Code, StringComparer.Ordinal).ToArray();
        var exported = await StrictCsv.ReadAsync(w.A, StaffDirectoryApi.PrivilegesExport);
        var staff = await StrictCsv.ReadAsync(w.A, StaffDirectoryApi.Export);

        Assert.NotEmpty(listed);
        Assert.Equal(listed, exported.Rows.Select(r => OperationWords.Parse(r["できること"])).Distinct().OrderBy(p => p.Code, StringComparer.Ordinal));
        Assert.Equal(listed, OperationWords.ParseAll(staff.RowOf(w.AStaff.User.UserId)["できる操作"]).OrderBy(p => p.Code, StringComparer.Ordinal)); // 管理者だけの人ができるのは、管理者だけの操作の全部
    }

    // ---- 監査（13節） ----

    [Fact]
    [Trait("Req", "SA-50")]
    [Trait("Req", "SA-51")]
    [Trait("Req", "NFR-010-3")]
    public async Task SA50_every_reading_and_every_export_is_audited_under_the_person_who_did_it_without_names()
    {
        var w = await ClinicAsync();
        var (a, b) = (await UserIdOf(w.AStaff), await UserIdOf(w.BStaff));
        async Task<(long, long, long, long)> CountsOfAsync() =>
            (await AuditRowsAsync(w.Tenant, ListedAction, a, w.Tenant.Id), await AuditRowsAsync(w.Tenant, ExportedAction, a, w.Tenant.Id),
             await AuditRowsAsync(w.Tenant, ListedAction, b, w.Tenant.Id), await AuditRowsAsync(w.Tenant, ExportedAction, b, w.Tenant.Id));

        await StaffDirectoryApi.TextAsync(w.A, StaffDirectoryApi.List);
        Assert.Equal((1, 0, 0, 0), await CountsOfAsync());
        await StaffDirectoryApi.TextAsync(w.A, StaffDirectoryApi.Export);
        Assert.Equal((1, 1, 0, 0), await CountsOfAsync());
        await StaffDirectoryApi.TextAsync(w.B, StaffDirectoryApi.Privileges);
        Assert.Equal((1, 1, 1, 0), await CountsOfAsync());
        await StaffDirectoryApi.TextAsync(w.B, StaffDirectoryApi.PrivilegesExport);
        Assert.Equal((1, 1, 1, 1), await CountsOfAsync());
        Assert.False(await AuditRowsContainAsync(w.Tenant, w.Doctor.User.DisplayName), "監査に職員の氏名が入っている");
        AssertLogsDoNotContain(w.Doctor.User.DisplayName);
    }

    [Fact]
    [Trait("Req", "SA-50")]
    [Trait("Req", "SA-51")]
    public async Task SA50_when_the_reading_cannot_be_audited_the_contents_are_not_returned()
    {
        var w = await ClinicAsync();
        await StaffOperator.BreakAuditAsync(Root);
        foreach (var path in StaffDirectoryApi.AdminPaths)
        {
            using var response = await w.A.GetAsync(path);
            Assert.True((int)response.StatusCode >= 500, $"{path} が {(int)response.StatusCode}");
            Assert.DoesNotContain(w.BStaff.User.UserId, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        await StaffOperator.RepairAuditAsync(Root);
        foreach (var path in StaffDirectoryApi.AdminPaths) await StaffDirectoryApi.TextAsync(w.A, path);
    }
}

/// <summary>
/// 登録のときの氏名（#1312 のレビューの申し送り。設計メモ 21.6節）。一覧と CSV でだれの行か分からない、見えない文字だけの氏名を作らせない。実装前の受入テスト。
/// </summary>
[Trait("Issue", "84")]
public sealed class Issue84RegistrationNameTests : Issue84DirectoryTestBase
{
    [Theory]
    [InlineData("\u3164")]
    [InlineData("\u2800")]
    [InlineData("\u115F\u1160")]
    [InlineData("\uFFA0")]
    [InlineData("\u3164 \u2800")]
    [InlineData("\uFFFE")]
    [Trait("Req", "SA-22")]
    public async Task SA22_a_name_that_looks_empty_is_refused_and_nobody_is_registered(string name)
    {
        var w = await TwoAdminsAsync();
        var counts = await CountsAsync(w.Tenant);

        using var response = await StaffRegistration.SendAsync(w.A, StaffRegistration.Body(NewUser, name, Guid.NewGuid(), Role.Nurse));

        await StaffRegistration.AssertInvalidAsync(response, "displayName", string.Join(' ', name.Select(c => $"U+{(int)c:X4}")));
        Assert.Equal(counts, await CountsAsync(w.Tenant));
        using var visible = await StaffRegistration.SendAsync(w.A, StaffRegistration.Body(NewUser, NewName, Guid.NewGuid(), Role.Nurse)); // 対照
        await ReadCreatedAsync(visible);
    }
}
