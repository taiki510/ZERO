using System.Net;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 職員の管理の操作を乱数（種を固定）で並べても、一覧・件数・知らせが DB の今の状態と合い続けること（#84 の実装E。docs/specs/staff-administration.md 9・10.1節、SA-50・52、
/// design-and-verification.md 3.5）。実装前の受入テスト。管理者3人・医師・看護師の医療機関で流す。
/// どの操作の後でも、一覧の1行がその人の今の職種・利用状態・版と合い、件数が知らせの中身と合い、知らせに出るべき行が過不足なく出て、確かめた項目だけが確かめたままで、だれも自分の行ったことを知らされない。
/// 終わりに、書き出し → 取り込みの往復をする（HZ-808。確かめた記録がある医療機関でも戻せること）。
/// 失敗の文には、種と操作の列だけを出す。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
public sealed class Issue84DirectoryOrderTests : Issue84DirectoryTestBase
{
    private const int Steps = 45;

    private static readonly string[] Operations = ["suspend", "resume", "disable", "return", "roles", "approve", "approve", "withdraw", "reset", "enrol", "setting", "ack", "ack"];

    private static readonly Role[][] RoleSets = [[Role.Admin], [Role.Admin, Role.Physician], [Role.Physician], [Role.Nurse], [Role.Clerk, Role.Nurse]];

    private sealed class Member(TestStaff staff)
    {
        public TestStaff Staff { get; } = staff;

        public TestUser Credentials { get; set; } = staff.User;

        public Browser? Browser { get; set; }

        /// <summary>この人が確かめた項目（試験の側の控え）。</summary>
        public HashSet<(string, string)> Confirmed { get; } = [];

        public string Name => Staff.User.UserId;
    }

    private readonly List<string> _steps = [];
    private readonly HashSet<string> _succeeded = [];
    private readonly List<Member> _people = [];
    private TestTenant _tenant = null!;
    private int _seed;
    private int _passwords;

    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting("Zero:LoginProtection:PerSourcePermitLimit", "1000"); // ログインの回数の制限は、この試験の対象でない
        builder.UseSetting("Zero:LoginProtection:PerLoginIdPermitLimit", "1000");
    }

    private string Because(string what) => $"{what}。種 {_seed}、操作の列：{string.Join(" ", _steps)}";

    [Theory]
    [InlineData(8450, false)]
    [InlineData(8451, false)]
    [InlineData(8450, true)]
    [InlineData(8451, true)]
    [Trait("Req", "SA-50")]
    [Trait("Req", "SA-52")]
    [Trait("Hazard", "HZ-802")]
    public async Task SA52_after_any_order_of_operations_the_list_the_counts_and_the_notices_match_what_happened(int seed, bool dual)
    {
        _seed = seed;
        _tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");
        await SetTenantSettingAsync(_tenant, "auth.idle_lock_after", "60");
        foreach (var (id, role) in new[] { ("test-admin-01", Role.Admin), ("test-admin-02", Role.Admin), ("test-admin-03", Role.Admin), ("test-doctor-01", Role.Physician), ("test-nurse-01", Role.Nurse) })
            _people.Add(new Member(await CreateStaffAsync(_tenant, id, "架空 " + id, role)));
        if (dual) await AllowSelfApprovalAsync(_tenant);
        var random = new Random(seed);
        var (a, b, c, d, n) = (_people[0], _people[1], _people[2], _people[3], _people[4]);

        // どの操作も1回は通ることを、決まった並びで先に確かめる
        foreach (var (operation, actor, target) in new[]
                 {
                     ("suspend", a, c), ("ack", b, b), ("resume", b, c), ("ack", c, c), ("setting", a, a), ("ack", b, b), ("reset", a, d), ("enrol", b, d), ("roles", a, n), ("approve", b, n),
                     ("suspend", a, d), ("disable", a, d), ("return", a, d), ("approve", b, d), ("ack", d, d), ("disable", a, c), ("withdraw", a, a),
                 }) await StepAsync(operation, actor, target, random, true);
        foreach (var operation in Operations.Distinct()) Assert.True(_succeeded.Contains(operation) || (dual && operation == "approve"), Because($"{operation} が1回も通っていない"));

        for (var i = 0; i < Steps; i++)
        {
            var operation = Operations[random.Next(Operations.Length)];
            var actor = operation == "ack" ? await SomeoneActiveAsync(random, false) : await SomeoneActiveAsync(random, true);
            await StepAsync(operation, actor, _people[random.Next(_people.Count)], random, false);
        }

        await StaffRoundTrip.VerifyAsync(Root.Database, Clock, _tenant, Because);
    }

    private async Task StepAsync(string operation, Member actor, Member target, Random random, bool planned)
    {
        _steps.Add($"{operation}:{actor.Name}→{target.Name}");
        Clock.Advance(TimeSpan.FromSeconds(1));
        await EnsureLoginAsync(actor);
        if (operation == "ack") await ConfirmSomeAsync(actor, random, planned);
        else await OperateAsync(operation, actor, target, random, planned);
        await CheckAsync();
    }

    private async Task ConfirmSomeAsync(Member person, Random random, bool planned)
    {
        var open = (await StaffDirectoryApi.NoticesAsync(person.Browser!)).Where(x => !x.Acknowledged).Select(x => x.Key).ToArray();
        var chosen = planned ? open.Take(1).ToArray() : [.. open.Where(_ => random.Next(2) == 0)];
        if (chosen.Length == 0) return;
        await StaffDirectoryApi.AckOkAsync(person.Browser!, chosen);
        person.Confirmed.UnionWith(chosen);
        _succeeded.Add("ack");
    }

    private async Task OperateAsync(string operation, Member actor, Member target, Random random, bool planned)
    {
        var admin = actor.Browser!;
        HttpResponseMessage response;
        switch (operation)
        {
            case "reset" or "enrol":
                response = operation == "reset" ? await ResetAsync(admin, target.Staff) : await EnrolAsync(admin, target.Staff);
                break;
            case "approve" or "withdraw":
                var decided = (await DecisionsAsync(_tenant)).Select(r => r.RequestId).ToHashSet();
                var open = (await RequestsAsync(_tenant)).Where(r => !decided.Contains(r.Id)).ToList();
                if (open.Count == 0) return;
                var id = planned ? open[^1].Id : open[random.Next(open.Count)].Id;
                response = operation == "approve" ? await StaffApproval.ApproveAsync(admin, id) : await StaffApproval.WithdrawAsync(admin, id);
                break;
            case "roles":
                response = await PutRolesNowAsync(admin, target.Staff, planned ? [Role.Clerk, Role.Nurse] : RoleSets[random.Next(RoleSets.Length)]);
                break;
            case "setting":
                response = await PutSettingAsync(admin, "staff.patient_registration_roles", planned || random.Next(2) == 0 ? NurseNames : ["clerk"]);
                break;
            default:
                response = await StaffUsage.SendAsync(admin, target.Staff.StaffId, operation switch { "suspend" => StaffUsage.Suspended, "disable" => StaffUsage.Disabled, _ => StaffUsage.Active }, (await StateAsync(target.Staff)).Revision);
                break;
        }

        using (response)
        {
            Assert.True((int)response.StatusCode < 500, Because($"{operation} が {(int)response.StatusCode}"));
            if (planned && operation is not "approve") Assert.True(response.IsSuccessStatusCode, Because($"決まった並びの {operation} が {(int)response.StatusCode}"));
            if (!response.IsSuccessStatusCode) return;
            _succeeded.Add(operation);
            if (operation == "reset") target.Credentials = target.Credentials with { Password = (string)(await JsonOf(response))!["resetCode"]! };
            if (operation == "enrol") target.Credentials = target.Credentials with { SecondFactorSecret = TenantExportTestBase.Base32Decode((string)(await JsonOf(response))!["secret"]!) };
        }
    }

    // ---- どの操作の後でも成り立つこと ----

    private async Task CheckAsync()
    {
        var viewer = _people.First(p => p.Browser is not null);
        foreach (var person in _people)
        {
            var (state, roles) = (await StateAsync(person.Staff), (await RolesOfAsync(person.Staff)).Roles);
            if (state.Status == StaffUsage.Active && IsAdmin(roles) && person.Browser is not null && await SessionStatusAsync(person.Browser) == HttpStatusCode.OK) viewer = person;
        }

        var list = await ListAsync(await AdminBrowserAsync(viewer));
        var counted = 0;
        foreach (var person in _people)
        {
            var row = StaffDirectoryApi.Row(list, person.Staff);
            var (state, roles) = (await StateAsync(person.Staff), await RolesOfAsync(person.Staff));
            Assert.True((person.Staff.StaffId.ToString(), roles.Roles, roles.Revision, state.Status, state.Revision)
                == ((string?)row["staffId"], string.Join(',', StaffDirectoryApi.Names(row["roles"])), (int)row["rolesRevision"]!, (string?)row["usageStatus"], (int)row["usageRevision"]!), Because($"{person.Name} の行が、今の状態と合わない"));
            if (state.Status != StaffUsage.Active) Assert.True((string?)row["session"]!["state"] == "none", Because($"{person.Name} は止まっているのに、ログイン中と出ている"));
            counted += (bool)row["usableAdmin"]! ? 1 : 0;
        }

        Assert.True(await StaffUsage.UsableAdminsAsync(Root, _tenant.Id, Clock.GetUtcNow()) == counted, Because("使える管理者の数が合わない"));

        foreach (var person in _people)
        {
            if (person.Browser is null || await SessionStatusAsync(person.Browser) != HttpStatusCode.OK) continue;
            var isAdmin = IsAdmin((await RolesOfAsync(person.Staff)).Roles);
            var notices = await StaffDirectoryApi.NoticesAsync(person.Browser);
            var (expected, undecided) = await ExpectedAsync(await UserIdOf(person.Staff), isAdmin);
            var actual = notices.Select(x => $"{x.Audience} {x.Kind} {x.Id}").Except(undecided).Order(StringComparer.Ordinal).ToArray();
            Assert.True(notices.Count == notices.Select(x => x.Key).Distinct().Count(), Because($"{person.Name} に、同じ行が2回出ている"));
            Assert.True(expected.SequenceEqual(actual), Because($"{person.Name} への知らせに、過不足がある（あるはず {expected.Length}件、実際 {actual.Length}件）"));
            Assert.True(notices.Where(x => x.Acknowledged).Select(x => x.Key).ToHashSet().SetEquals(person.Confirmed.Intersect(notices.Select(x => x.Key))), Because($"{person.Name} の、確かめた項目が合わない"));
            var (unacknowledged, pending) = await StaffDirectoryApi.CountAsync(person.Browser);
            Assert.True(unacknowledged == notices.Count(x => !x.Acknowledged), Because($"{person.Name} の件数が、中身と合わない"));
            Assert.True(pending == (isAdmin ? (await StaffApproval.ListAsync(person.Browser, StaffApproval.Pending)).Count : null), Because($"{person.Name} の承認待ちの数が合わない"));
        }
    }

    /// <summary>
    /// この人に出るはずの知らせを、元の表から数える（9節の表と 21.6節を、試験の側で書き直したもの）。
    /// 出すかを決めていない行（21.6節：自分が対象で自分も関わった変更、1人で承認した管理者の無効化）は別に返し、比べない。
    /// </summary>
    private async Task<(string[] Expected, string[] Undecided)> ExpectedAsync(Guid user, bool isAdmin)
    {
        await using var connection = await StaffUsage.OpenAdminAsync(Root);
        await using var command = new NpgsqlCommand(
            """
            WITH change AS (
              SELECT 'password_reset' AS kind, id::text AS id, user_id AS target, reset_by AS actor, NULL::uuid AS approver, false AS to_admins, false AS undecided FROM access.password_reset WHERE tenant_id = @t
              UNION ALL SELECT 'second_factor_change', id::text, user_id, changed_by, NULL, false, false FROM access.second_factor_change WHERE tenant_id = @t
              UNION ALL SELECT 'staff_role_change', c.id::text, s.user_id, c.changed_by, c.approved_by, c.approval_kind = 'self', false
                FROM access.staff_role_change c JOIN access.staff s ON s.tenant_id = c.tenant_id AND s.id = c.staff_id WHERE c.tenant_id = @t
              UNION ALL SELECT 'user_usage_change', u.id::text, u.user_id, u.changed_by, u.approved_by,
                  (u.approval_kind = 'self' AND u.status_before = 'disabled')
                  OR ((u.status_after = 'suspended' OR (u.status_before = 'suspended' AND u.status_after = 'active')) AND was.admin),
                  u.approval_kind = 'self' AND u.status_after = 'disabled'
                FROM access.user_usage_change u JOIN access.staff s ON s.tenant_id = u.tenant_id AND s.user_id = u.user_id
                CROSS JOIN LATERAL (SELECT coalesce( -- その操作の時点で、管理者だったか
                  (SELECT 'admin' = ANY (c.roles_after) FROM access.staff_role_change c WHERE c.tenant_id = s.tenant_id AND c.staff_id = s.id AND c.changed_at <= u.changed_at ORDER BY c.id DESC LIMIT 1),
                  (SELECT 'admin' = ANY (c.roles_before) FROM access.staff_role_change c WHERE c.tenant_id = s.tenant_id AND c.staff_id = s.id ORDER BY c.id LIMIT 1),
                  EXISTS (SELECT 1 FROM access.staff_role r WHERE r.tenant_id = s.tenant_id AND r.staff_id = s.id AND r.role = 'admin')) AS admin) was
                WHERE u.tenant_id = @t
              UNION ALL SELECT 'permission_setting_change', id::text, NULL, changed_by, NULL, true, false FROM access.permission_setting_change WHERE tenant_id = @t
              UNION ALL SELECT 'approval_policy_change', id::text, NULL, changed_by, NULL, true, false FROM access.approval_policy_change WHERE tenant_id = @t)
            SELECT CASE WHEN target = @u THEN 'self ' ELSE 'admins ' END || kind || ' ' || id, undecided OR (target = @u AND approver IS NOT NULL AND (actor = @u OR approver = @u))
            FROM change
            WHERE undecided OR (target = @u AND (actor IS DISTINCT FROM @u OR approver IS NOT NULL)) OR (@admin AND to_admins AND target IS DISTINCT FROM @u AND actor IS DISTINCT FROM @u)
            """, connection);
        command.Parameters.AddWithValue("t", _tenant.Id);
        command.Parameters.AddWithValue("u", user);
        command.Parameters.AddWithValue("admin", isAdmin);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<(string Key, bool Undecided)>();
        while (await reader.ReadAsync(Ct)) rows.Add((reader.GetString(0), reader.GetBoolean(1)));
        return ([.. rows.Where(r => !r.Undecided).Select(r => r.Key).Order(StringComparer.Ordinal)], [.. rows.Where(r => r.Undecided).Select(r => r.Key)]);
    }

    private static bool IsAdmin(string roles) => roles.Split(',').Contains("admin", StringComparer.Ordinal);

    private async Task<Browser> AdminBrowserAsync(Member preferred)
    {
        if (IsAdmin((await RolesOfAsync(preferred.Staff)).Roles) && (await StateAsync(preferred.Staff)).Status == StaffUsage.Active)
        {
            await EnsureLoginAsync(preferred);
            return preferred.Browser!;
        }

        var admin = await SomeoneActiveAsync(new Random(_seed), true);
        await EnsureLoginAsync(admin);
        return admin.Browser!;
    }

    private async Task EnsureLoginAsync(Member person)
    {
        if (person.Browser is not null && await SessionStatusAsync(person.Browser) == HttpStatusCode.OK) return;
        var (browser, status, body) = await TryLoginAsync(person.Credentials);
        if (status == HttpStatusCode.Forbidden && RequiresPasswordChange(body)) // 再設定の後の、最初のログイン
        {
            var own = $"Kakuu-Pass-Order{++_passwords}x2026";
            using (var change = await browser.PostAsync(AuthApi.ChangePassword, new { currentPassword = person.Credentials.Password, newPassword = own })) Assert.True(change.IsSuccessStatusCode, Because($"{person.Name} のパスワードの変更が {(int)change.StatusCode}"));
            person.Credentials = person.Credentials with { Password = own };
            (browser, status, _) = await TryLoginAsync(person.Credentials);
        }

        Assert.True(status == HttpStatusCode.OK, Because($"{person.Name} のログインが {(int)status}"));
        person.Browser = browser;
    }

    private async Task<Member> SomeoneActiveAsync(Random random, bool admin)
    {
        foreach (var person in _people.OrderBy(_ => random.Next()).ToList())
            if ((!admin || IsAdmin((await RolesOfAsync(person.Staff)).Roles)) && (await StateAsync(person.Staff)).Status == StaffUsage.Active) return person;
        throw new Xunit.Sdk.XunitException(Because("操作できる人がいない"));
    }
}
