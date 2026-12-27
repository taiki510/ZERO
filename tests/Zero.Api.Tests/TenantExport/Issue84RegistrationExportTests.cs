using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Access;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// API で登録した職員の書き出しと取り込み（#84 の実装C。docs/specs/staff-administration.md 14節、SA-70 のうち実装Cの分、SA-22 の最後の文）。実装前の受入テスト。
/// 取り込みが、正しく使った医療機関の書き出しを拒む誤りは、操作の間に別の操作を挟んだときに起きてきた。そこで、登録と承認の間に、停止・解除・無効化・資格情報の発行などを挟む並びを1つずつ往復させる。
/// 並びを乱数で変えた後の往復は、Access の Issue84ApprovalOrderIndependenceTests・Issue84RegistrationOrderIndependenceTests が見る。
/// </summary>
[Trait("Issue", "84")]
[Trait("Req", "SA-70")]
public sealed class Issue84RegistrationExportTests : TenantExportTestBase
{
    private const string UserFile = "access/user.ndjson";
    private const string StaffFile = "access/staff.ndjson";
    private const string NobodyId = "d0000000-0000-4000-8000-0000000000d0";
    private const string Newcomer = "yamada.taro";
    private const string Method = "対面で職員証を確認（試験の印ZQ）";

    /// <summary>登録した人を足す直前の形の版（tenant-export.md 5.4節。版38が申請と承認＝実装B）。</summary>
    private const int VersionBeforeRegistration = 38;

    private sealed record World(TestTenant Tenant, Browser A, TestStaff AStaff, Browser B, TestStaff BStaff);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting("Zero:LoginProtection:PerSourcePermitLimit", "1000"); // ログインの回数の制限は、この試験の対象でない
        builder.UseSetting("Zero:LoginProtection:PerLoginIdPermitLimit", "1000");
    }

    private async Task<World> WorldAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");
        var (a, aStaff) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var (b, bStaff) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        return new World(tenant, a, aStaff, b, bStaff);
    }

    private static async Task OkAsync(Task<HttpResponseMessage> sending)
    {
        using var response = await sending;
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NoContent, $"準備の操作が {(int)response.StatusCode}：{await response.Content.ReadAsStringAsync(Token)}");
    }

    private static async Task<(Guid Staff, Guid Change)> RegisterAsync(Browser admin, string userId, params Role[] roles)
    {
        using var response = await StaffRegistration.SendAsync(admin, StaffRegistration.Body(userId, $"試験 {userId}", Guid.NewGuid(), roles));
        var text = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"登録が {(int)response.StatusCode}：{text}");
        var json = JsonNode.Parse(text)!;
        return (Guid.Parse((string)json["staffId"]!), Guid.Parse((string)json["change"]!["id"]!));
    }

    private async Task<Guid> RequestRolesAsync(Browser admin, Guid staff, params Role[] roles)
    {
        using var response = await StaffApproval.PutRolesAsync(admin, staff, (await StaffApproval.RolesAsync(Root, staff)).Revision, StaffApproval.Reason, roles);
        return await StaffApproval.AcceptedIdAsync(response);
    }

    private async Task<Guid> RequestUsageAsync(Browser admin, Guid staff, string status)
    {
        using var response = await StaffUsage.SendAsync(admin, staff, status, (await StaffUsage.StateAsync(Root, staff)).Revision, StaffApproval.Reason);
        return await StaffApproval.AcceptedIdAsync(response);
    }

    private static Task ResetAsync(Browser admin, string userId) => OkAsync(admin.PostAsync(AuthApi.AdminResetPassword(userId), new { identityVerificationMethod = Method }));

    private static Task EnrolAsync(Browser admin, string userId) => OkAsync(admin.SendAsync(HttpMethod.Put, StaffUsage.SecondFactorPath(userId), new { identityVerificationMethod = Method }));

    private Task VerifyAsync(World w, string what) => StaffRoundTrip.VerifyAsync(Root.Database, Clock, w.Tenant, m => $"{what}：{m}");

    // ---- 操作の間に、別の操作を挟む ----

    [Theory]
    [InlineData("approved")]
    [InlineData("suspended-then-approved")]
    [InlineData("suspended-resumed-then-approved")]
    [InlineData("issued-then-approved")]
    [InlineData("password-only-then-approved")]
    [InlineData("disabled-returned-then-approved")]
    [InlineData("withdrawn-requested-again-by-the-other-admin")]
    [InlineData("requested-while-suspended-resumed-then-approved")]
    [InlineData("another-registration-in-between")]
    [InlineData("requester-suspended-then-requested-by-the-other-admin")]
    [InlineData("approved-as-admin-disabling-requested-suspended-resumed-then-approved")]
    [InlineData("approved-role-changed-while-suspended")]
    [InlineData("dual-role-applied-at-once-then-suspended-disabled-and-returned")]
    [Trait("Status", "Pending")]
    [Trait("Req", "SA-14")]
    [Trait("Req", "SA-21")]
    public async Task SA70_part_C_a_registration_with_other_operations_in_between_survives_the_round_trip(string sequence)
    {
        var w = await WorldAsync();
        if (sequence.StartsWith("dual", StringComparison.Ordinal)) await StaffApproval.AllowSelfApprovalInDbAsync(Root, w.Tenant.Id);
        var asAdmin = sequence.StartsWith("approved-as-admin", StringComparison.Ordinal);
        var (staff, change) = await RegisterAsync(w.A, Newcomer, asAdmin ? Role.Admin : Role.Nurse);
        var expected = (Roles: asAdmin ? "admin" : "nurse", RolesRevision: 1, Status: StaffUsage.Active, UsageRevision: 0);
        switch (sequence)
        {
            case "approved":
                await OkAsync(StaffApproval.ApproveAsync(w.B, change));
                break;
            case "suspended-then-approved":
                await StaffUsage.SuspendOkAsync(Root, w.A, staff);
                await OkAsync(StaffApproval.ApproveAsync(w.B, change));
                expected = expected with { Status = StaffUsage.Suspended, UsageRevision = 1 };
                break;
            case "suspended-resumed-then-approved":
                await StaffUsage.SuspendOkAsync(Root, w.A, staff);
                await StaffUsage.ResumeOkAsync(Root, w.B, staff);
                await OkAsync(StaffApproval.ApproveAsync(w.B, change));
                expected = expected with { UsageRevision = 2 };
                break;
            case "issued-then-approved":
                await ResetAsync(w.A, Newcomer);
                await EnrolAsync(w.B, Newcomer);
                await OkAsync(StaffApproval.ApproveAsync(w.B, change));
                break;
            case "password-only-then-approved":
                await ResetAsync(w.A, Newcomer);
                await OkAsync(StaffApproval.ApproveAsync(w.B, change));
                break;
            case "disabled-returned-then-approved":
                await StaffUsage.DisableOkAsync(Root, w.A, staff);
                await OkAsync(StaffApproval.ApproveAsync(w.B, await RequestUsageAsync(w.A, staff, StaffUsage.Active)));
                await OkAsync(StaffApproval.ApproveAsync(w.B, change)); // 職種の申請は、無効の間だけ承認できない。戻った後は、職種の版が変わっていないので承認できる
                expected = expected with { UsageRevision = 3 };
                break;
            case "withdrawn-requested-again-by-the-other-admin":
                await OkAsync(StaffApproval.WithdrawAsync(w.A, change));
                await OkAsync(StaffApproval.ApproveAsync(w.A, await RequestRolesAsync(w.B, staff, Role.Nurse)));
                break;
            case "requested-while-suspended-resumed-then-approved": // 止まっている間に頼まれ、解けた後に承認された（#1283 の動作確認の推奨 R2）
                await OkAsync(StaffApproval.RejectAsync(w.B, change));
                await StaffUsage.SuspendOkAsync(Root, w.A, staff);
                var whileSuspended = await RequestRolesAsync(w.A, staff, Role.Nurse);
                await StaffUsage.ResumeOkAsync(Root, w.A, staff);
                await OkAsync(StaffApproval.ApproveAsync(w.B, whileSuspended));
                expected = expected with { UsageRevision = 2 };
                break;
            case "another-registration-in-between":
                var (other, otherChange) = await RegisterAsync(w.B, "yamada.hanako", Role.Clerk);
                await OkAsync(StaffApproval.ApproveAsync(w.A, otherChange));
                await OkAsync(StaffApproval.ApproveAsync(w.B, change));
                Assert.Equal(("clerk", 1), await StaffApproval.RolesAsync(Root, other));
                break;
            case "requester-suspended-then-requested-by-the-other-admin":
                var c = await CreateStaffAsync(w.Tenant, "test-admin-03", "架空 管理三", Role.Admin);
                await StaffUsage.SuspendOkAsync(Root, w.B, w.AStaff.StaffId);
                using (var old = await StaffApproval.ApproveAsync(w.B, change)) await StaffUsage.AssertProblemAsync(old, HttpStatusCode.Conflict, StaffApproval.RequesterChanged);
                var renewed = await RequestRolesAsync(w.B, staff, Role.Nurse); // 前の申請は、決まらないまま残る
                Clock.Advance(TimeSpan.FromSeconds(30));
                var third = NewBrowser();
                await OkAsync(third.LoginAsync(c.User, Clock.GetUtcNow()));
                await OkAsync(StaffApproval.ApproveAsync(third, renewed));
                break;
            case "approved-as-admin-disabling-requested-suspended-resumed-then-approved":
                await OkAsync(StaffApproval.ApproveAsync(w.B, change));
                var disabling = await RequestUsageAsync(w.A, staff, StaffUsage.Disabled);
                await StaffUsage.SuspendOkAsync(Root, w.A, staff);
                await StaffUsage.ResumeOkAsync(Root, w.B, staff);
                await OkAsync(StaffApproval.ApproveAsync(w.B, disabling));
                expected = expected with { Status = StaffUsage.Disabled, UsageRevision = 3 };
                break;
            case "approved-role-changed-while-suspended":
                await OkAsync(StaffApproval.ApproveAsync(w.B, change));
                var second = await RequestRolesAsync(w.A, staff, Role.Clerk, Role.Nurse);
                await StaffUsage.SuspendOkAsync(Root, w.B, staff);
                await OkAsync(StaffApproval.ApproveAsync(w.B, second));
                await StaffUsage.ResumeOkAsync(Root, w.A, staff);
                expected = ("clerk,nurse", 2, StaffUsage.Active, 2);
                break;
            default:
                await StaffUsage.DisableOkAsync(Root, w.A, staff);
                using (var back = await StaffUsage.SendAsync(w.A, staff, StaffUsage.Active, 2, StaffApproval.Reason)) Assert.Equal(HttpStatusCode.OK, back.StatusCode); // 兼務なので、自分で承認してすぐ戻る
                expected = expected with { UsageRevision = 3 };
                break;
        }

        var (roles, usage) = (await StaffApproval.RolesAsync(Root, staff), await StaffUsage.StateAsync(Root, staff));
        Assert.Equal(expected, (roles.Roles, roles.Revision, usage.Status, usage.Revision)); // 並びが、名乗ったとおりに起きている
        await VerifyAsync(w, sequence);
    }

    // ---- 登録した人のすべての状態 ----

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "SA-23")]
    [Trait("Req", "NFR-010-1")]
    public async Task SA70_part_C_people_registered_through_the_api_in_every_state_survive_with_the_person_who_registered_them()
    {
        var w = await WorldAsync();
        var cStaff = await CreateStaffAsync(w.Tenant, "test-admin-03", "架空 管理三", Role.Admin);
        var dStaff = await CreateStaffAsync(w.Tenant, "test-admin-04", "架空 管理四", Role.Admin);
        async Task<Browser> InAsync(TestStaff who)
        {
            Clock.Advance(TimeSpan.FromSeconds(30));
            var browser = NewBrowser();
            await OkAsync(browser.LoginAsync(who.User, Clock.GetUtcNow()));
            return browser;
        }

        await RegisterAsync(w.A, "expired.one", Role.Nurse);
        Clock.Advance(StaffApproval.Lifetime + TimeSpan.FromDays(1));
        var (a, b, c, d) = (await InAsync(w.AStaff), await InAsync(w.BStaff), await InAsync(cStaff), await InAsync(dStaff));
        await RegisterAsync(a, "pending.one", Role.Nurse);
        await RegisterAsync(a, "pending.two", Role.Nurse);
        await ResetAsync(a, "pending.two"); // 仮のパスワードだけ
        await RegisterAsync(a, "pending.three", Role.Nurse);
        await EnrolAsync(b, "pending.three"); // 鍵だけ
        var (issued, issuedChange) = await RegisterAsync(a, "issued.one", Role.Admin);
        await OkAsync(StaffApproval.ApproveAsync(b, issuedChange));
        await ResetAsync(a, "issued.one");
        await EnrolAsync(b, "issued.one");
        await OkAsync(StaffApproval.RejectAsync(b, (await RegisterAsync(a, "rejected.one", Role.Nurse)).Change));
        var (byDemoted, _) = await RegisterAsync(c, "by.demoted", Role.Nurse);
        await OkAsync(StaffApproval.ApproveAsync(b, await RequestRolesAsync(a, cStaff.StaffId, Role.Clerk))); // 登録した C が、後で降格した
        var (byDisabled, _) = await RegisterAsync(d, "by.disabled", Role.Nurse);
        await OkAsync(StaffApproval.ApproveAsync(b, await RequestUsageAsync(a, dStaff.StaffId, StaffUsage.Disabled))); // 登録した D が、後で無効になった
        var (suspended, suspendedChange) = await RegisterAsync(a, "suspended.one", Role.Nurse);
        await OkAsync(StaffApproval.ApproveAsync(b, suspendedChange));
        await StaffUsage.SuspendOkAsync(Root, a, suspended);
        await StaffUsage.DisableOkAsync(Root, a, (await RegisterAsync(a, "disabled.one", Role.Nurse)).Staff); // 資格情報も職種もないまま無効にした

        await VerifyAsync(w, "登録した人のすべての状態");

        var folder = await ExportOkAsync(w.Tenant);
        var (aUser, bUser) = (await StaffUsage.UserIdAsync(Root, w.AStaff.StaffId), await StaffUsage.UserIdAsync(Root, w.BStaff.StaffId));
        var rows = RowsOf(folder, StaffFile).ToDictionary(r => Guid.Parse((string)r["id"]!));
        string? RegisteredBy(Guid staff) => (string?)rows[staff]["registeredBy"];
        Assert.Equal(aUser.ToString(), RegisteredBy(issued)); // 承認した人（B）でなく、登録した人
        Assert.Equal((await StaffUsage.UserIdAsync(Root, cStaff.StaffId)).ToString(), RegisteredBy(byDemoted));
        Assert.Equal((await StaffUsage.UserIdAsync(Root, dStaff.StaffId)).ToString(), RegisteredBy(byDisabled));
        Assert.All(rows, r => Assert.True(r.Value.ContainsKey("registeredBy")));
        Assert.Null(RegisteredBy(w.AStaff.StaffId)); // 運用者が作った人
        var raw = RawOf(folder);
        Assert.DoesNotContain("registerRequestId", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Method, raw, StringComparison.Ordinal); // 本人確認の方法（認証のデータ）は書き出さない
        Assert.DoesNotContain("not_issued", raw, StringComparison.Ordinal);

        // 取り込んだ先：登録した人が残り、前の承認待ちは承認できず、登録した人にも資格情報を出し直せる
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        Assert.Equal(aUser.ToString(), (string?)await StaffUsage.ScalarAsync(target.Root, "SELECT registered_by::text FROM access.staff WHERE id = @s", ("s", issued)));
        Assert.Equal(0L, await StaffUsage.ScalarAsync(target.Root, "SELECT count(*) FROM access.staff WHERE register_request_id IS NOT NULL"));
        Assert.Equal(0L, await StaffUsage.ScalarAsync(target.Root, "SELECT count(*) FROM access.second_factor_change"));
        var (ta, _) = await ReissueAndLoginAsync(target, w.Tenant, w.AStaff.User.UserId, w.AStaff.User.DisplayName);
        var (tb, _) = await ReissueAndLoginAsync(target, w.Tenant, w.BStaff.User.UserId, w.BStaff.User.DisplayName);
        Assert.Empty(await StaffApproval.ListAsync(tb, StaffApproval.Pending));
        await ResetAsync(ta, "pending.one"); // 未発行だった人も、取り込んだ先では「再発行を待つ」から始まり、2人でそろえられる
        await EnrolAsync(tb, "pending.one");
        Assert.Equal(StaffRegistration.Active, (await StaffRegistration.GetAsync(target.Root, w.Tenant.Id, "pending.one")).CredentialStatus);
        var (again, output, secret) = await ReissueAsync(target, w.Tenant.Code, "issued.one"); // 登録された管理者も、取り込んだ先ではこの命令で戻せる
        Assert.True(again == 0 && secret is not null, output);
        Assert.NotEqual(0, (await ReissueAsync(target, w.Tenant.Code, "issued.one")).Exit); // 1回だけ
        Assert.NotEqual(bUser, aUser);
    }

    // ---- 細工と、古い形の版 ----

    [Fact]
    [Trait("Status", "Pending")]
    public async Task SA70_part_C_a_person_registered_by_somebody_who_is_not_in_the_export_is_rejected_and_nothing_is_written()
    {
        var w = await WorldAsync();
        await RegisterAsync(w.A, Newcomer, Role.Nurse);
        var folder = Clone(await ExportOkAsync(w.Tenant));
        Rewrite(folder, StaffFile, rows =>
        {
            Assert.Single(rows, r => (string?)r["registeredBy"] is not null)["registeredBy"] = NobodyId;
            return rows;
        });
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, folder);

        Assert.Equal(1, exit);
        Assert.Contains("の項目 registeredBy が規則 reference.missing に反しています", output, StringComparison.Ordinal);
        Assert.DoesNotContain(NobodyId, output, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.user_account WHERE tenant_id = @t", ("t", w.Tenant.Id)));
    }

    [Fact]
    [Trait("Status", "Pending")]
    public async Task SA70_part_C_a_person_registered_by_somebody_who_was_not_an_admin_is_imported_as_it_is()
    {
        // 登録した時点の職種は確かめない（14節）。確かめると、時計の戻りや古い版から来た正しい書き出しを拒みうる
        var w = await WorldAsync();
        var nurse = await CreateStaffAsync(w.Tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        var nurseUser = (await StaffUsage.UserIdAsync(Root, nurse.StaffId)).ToString();
        var (staff, _) = await RegisterAsync(w.A, Newcomer, Role.Nurse);
        var folder = Clone(await ExportOkAsync(w.Tenant));
        Rewrite(folder, StaffFile, rows =>
        {
            rows.Single(r => (string?)r["id"] == staff.ToString())["registeredBy"] = nurseUser;
            return rows;
        });
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        Assert.Equal(nurseUser, (string?)await StaffUsage.ScalarAsync(target.Root, "SELECT registered_by::text FROM access.staff WHERE id = @s", ("s", staff)));
    }

    [Fact]
    [Trait("Status", "Pending")]
    public async Task SA70_part_C_an_export_of_the_version_before_registrations_is_read_with_nobody_as_the_person_who_registered()
    {
        var w = await WorldAsync();
        var (staff, change) = await RegisterAsync(w.A, Newcomer, Role.Nurse);
        await OkAsync(StaffApproval.ApproveAsync(w.B, change));
        var folder = Clone(await ExportOkAsync(w.Tenant));
        Rewrite(folder, StaffFile, rows =>
        {
            foreach (var row in rows) Assert.True(row.Remove("registeredBy"), "書き出しに registeredBy がない");
            return rows;
        });
        RewriteManifest(folder, m =>
        {
            Assert.True((int)m["formatVersion"]! > VersionBeforeRegistration, "項目を足したのに、形の版が上がっていない");
            m["formatVersion"] = VersionBeforeRegistration;
        });
        var target = await NewTargetAsync();

        await ImportOkAsync(target, folder);

        Assert.Equal(("nurse", 1), await StaffApproval.RolesAsync(target.Root, staff));
        Assert.Equal(0L, await StaffUsage.ScalarAsync(target.Root, "SELECT count(*) FROM access.staff WHERE registered_by IS NOT NULL"));
    }

    // ---- 登録の口だけの決まりを、取り込みに広げない（SA-22 の最後の文） ----

    [Fact]
    [Trait("Req", "SA-22")]
    [Trait("Req", "NFR-010-1")]
    public async Task SA22_people_whose_names_and_login_ids_the_registration_would_refuse_still_survive_the_round_trip()
    {
        var w = await WorldAsync();
        var names = new Dictionary<string, string>
        {
            ["admin"] = "架空 共有", ["nurse01"] = new string('長', 100), ["old.one"] = "試験\u202E太郎", ["old.two"] = "試験\u200B太郎", ["old.three"] = "試験\u2028太郎", ["old.four"] = "試験\t太郎",
        };
        foreach (var (userId, name) in names) await CreateStaffAsync(w.Tenant, userId, name, Role.Nurse);

        await VerifyAsync(w, "前からいる人の氏名と利用者ID");

        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportOkAsync(w.Tenant));
        foreach (var (userId, name) in names)
            Assert.Equal(name, (string?)await StaffUsage.ScalarAsync(target.Root, "SELECT display_name FROM access.user_account WHERE login_id = @l", ("l", userId)));
    }

    // ---- 資格情報の版の上限 ----

    [Fact]
    public async Task SA70_the_largest_accepted_credential_revision_goes_in_once_and_the_next_export_is_refused_with_its_rule()
    {
        // 往復のたびに版が1つ進むので、上限ちょうどの書き出しは、入れた先からもう一度は往復できない（どの上限でも同じ）。
        // 操作では届かない大きさなので限界として認める（14節・21.3節）。黙って別の値で入ることがないことを固定する
        const int Largest = 1_000_000_000;
        var w = await WorldAsync();
        var folder = Clone(await ExportOkAsync(w.Tenant));
        Rewrite(folder, UserFile, rows =>
        {
            rows.Single(r => (string?)r["loginId"] == w.AStaff.User.UserId)["credentialRevision"] = Largest;
            return rows;
        });
        var first = await NewTargetAsync();
        await ImportOkAsync(first, folder);
        Assert.Equal(Largest + 1, (await StaffUsage.StateAsync(first.Root, w.AStaff.StaffId)).CredentialRevision);
        await ReissueAndLoginAsync(first, w.Tenant, w.AStaff.User.UserId, w.AStaff.User.DisplayName); // 入れた先では、上限を超えても普通に使える

        var second = await NewTargetAsync();
        var (exit, output) = await ImportAsync(second, await ExportOkAsync(w.Tenant, first.Database));

        Assert.Equal(1, exit);
        Assert.Contains("の項目 credentialRevision が規則 value.out_of_range に反しています", output, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(second.Database, "SELECT count(*) FROM access.user_account WHERE tenant_id = @t", ("t", w.Tenant.Id)));
    }
}
