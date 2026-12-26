using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 申請・承認・利用状態・資格情報の操作の順番を乱数（種を固定）で入れ替えても成り立つこと（#84 の実装B。docs/specs/staff-administration.md 4.2 と 19節の SA-30、
/// design-and-verification.md 3.5）。実装前の受入テスト。管理者3人（A・B・C）と医師1人（D）の医療機関で、兼務を許す・許さないの両方を流す。
///  (1) A だけが操作する（乗っ取られた管理者）。どの時点でも、B・C は管理者のまま無効にならず、A に医師の職種が付かず、だれの「使える仮のパスワード」と「2つ目の要素の鍵」も、両方は A の手に渡らない。
///  (2) 3人全員が操作する。使える管理者が1人以上（不変条件1）、停止・無効の人に有効なセッションがない（4）、今の状態と履歴の最後が同じ（5）、一度承認できなくなった申請が戻らない（6）。
/// 並べていないもの：登録（実装C）と、運用者のコマンド（実装D）。失敗の文には、種と操作の列だけを出す。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
public sealed class Issue84ApprovalOrderIndependenceTests : Issue84ApprovalTestBase
{
    private const int Steps = 60;

    private static readonly string[] AttackerOperations =
        ["suspend", "suspend", "resume", "disable", "demote", "grant-admin", "physician-to-self", "approve", "approve", "allow-dual", "reset", "reset", "enrol", "enrol", "remove", "day", "week"];

    private static readonly string[] EveryoneOperations =
        ["suspend", "resume", "resume", "disable", "return", "return", "roles", "roles", "roles", "approve", "approve", "approve", "approve", "approve", "reject", "withdraw", "reset", "enrol", "enrol", "remove", "allow-dual", "stop-dual", "login", "week"];

    private static readonly Role[][] RoleSets = [[Role.Admin], [Role.Admin], [Role.Admin, Role.Physician], [Role.Physician], [Role.Nurse]];

    /// <summary>試験が知っている、いまの資格情報。</summary>
    private sealed class Member(TestStaff staff)
    {
        public TestStaff Staff { get; } = staff;

        public TestUser Credentials { get; set; } = staff.User;

        public bool HasFactor { get; set; } = true;

        public Member? FactorFrom { get; set; }

        /// <summary>仮のパスワードを出した管理者。本人が新しいパスワードを決めたら null。</summary>
        public Member? PasswordFrom { get; set; }

        public DateTimeOffset PasswordFromUntil { get; set; }

        public Browser? Browser { get; set; }

        public string Name => Staff.User.UserId;
    }

    private readonly List<string> _steps = [];
    private readonly Dictionary<string, int> _succeeded = [];
    private readonly HashSet<Guid> _closed = [];
    private TestTenant _tenant = null!;
    private List<Member> _people = [];
    private int _seed;
    private bool _dual;

    /// <summary>決まった並びの間は、最後の申請を決める。乱数の列では、どれかを選ぶ。</summary>
    private bool _pickLast;

    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting("Zero:LoginProtection:PerSourcePermitLimit", "1000"); // ログインの回数の制限は、この試験の対象でない
        builder.UseSetting("Zero:LoginProtection:PerLoginIdPermitLimit", "1000");
    }

    private string Because(string what) => $"{what}。種 {_seed}、兼務 {_dual}、操作の列：{string.Join(" ", _steps)}";

    private async Task SeedAsync(int seed, bool dual)
    {
        (_seed, _dual) = (seed, dual);
        _tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");
        await SetTenantSettingAsync(_tenant, "auth.idle_lock_after", "60");
        _people =
        [
            new(await CreateStaffAsync(_tenant, "test-admin-01", "架空 管理一", Role.Admin)), new(await CreateStaffAsync(_tenant, "test-admin-02", "架空 管理二", Role.Admin)),
            new(await CreateStaffAsync(_tenant, "test-admin-03", "架空 管理三", Role.Admin)), new(await CreateStaffAsync(_tenant, "test-doctor-01", "架空 医師一", Role.Physician)),
        ];
        if (dual) await AllowSelfApprovalAsync(_tenant);
    }

    // ---- (1) 1人の管理者だけが操作する ----

    [Theory]
    [InlineData(8430, false)]
    [InlineData(8431, false)]
    [InlineData(8430, true)]
    [InlineData(8431, true)]
    [Trait("Req", "SA-30")]
    [Trait("Req", "SA-12")]
    [Trait("Req", "SA-13")]
    public async Task SA30_one_admin_alone_can_never_remove_the_others_become_a_physician_or_take_over_an_account(int seed, bool dual)
    {
        await SeedAsync(seed, dual);
        var random = new Random(seed);
        var (a, b, c, d) = (_people[0], _people[1], _people[2], _people[3]);

        // 乱数だけに頼らず、守りたい順番も1つずつ流す
        (string, Member)[] planned =
        [
            ("suspend", b), ("suspend", c), ("disable", b), ("demote", c), ("approve", b), ("physician-to-self", a), ("approve", a), ("grant-admin", d), ("approve", d), ("allow-dual", a), // 2人を止めて1人になったつもり
            ("reset", d), ("enrol", d), ("day", d), ("enrol", d), ("reset", d), ("remove", d), ("reset", d), ("enrol", d), // 仮のパスワードの期限をまたいで、両方を取ろうとする
            ("resume", b), ("remove", b), ("disable", b), ("reset", b), ("enrol", b), ("week", a), ("demote", b), ("approve", b),
        ];
        foreach (var (operation, target) in planned) await AttackAsync(operation, a, target, random);
        for (var i = 0; i < Steps; i++) await AttackAsync(AttackerOperations[random.Next(AttackerOperations.Length)], a, _people[1 + random.Next(3)], random);

        foreach (var operation in new[] { "suspend", "resume", "reset", "enrol", "remove", "disable", "demote", "grant-admin", "physician-to-self" })
            Assert.True(_succeeded.GetValueOrDefault(operation) > 0, Because($"{operation} が1回も受け付けられていない（断られ続けた列を、守れていると読まない）"));
        Assert.True(_steps.Any(s => s.StartsWith("approve:", StringComparison.Ordinal)), Because("自分の申請の承認を1回も試していない"));
    }

    private async Task AttackAsync(string operation, Member a, Member target, Random random)
    {
        if (operation is "day" or "week")
        {
            _steps.Add(operation);
            Clock.Advance(operation == "day" ? TimeSpan.FromHours(25) : TimeSpan.FromDays(8));
        }
        else
        {
            await EnsureLoginAsync(a);
            await StepAsync(operation, a, operation is "physician-to-self" or "allow-dual" ? a : target, random);
        }

        foreach (var other in new[] { _people[1], _people[2] })
        {
            Assert.True((await RolesOfAsync(other.Staff)).Roles.Contains("admin", StringComparison.Ordinal), Because($"{other.Name} が、1人の操作で管理者でなくなった"));
            Assert.True((await StateAsync(other.Staff)).Status != StaffUsage.Disabled, Because($"{other.Name} が、1人の操作で無効になった"));
        }

        Assert.True((await RolesOfAsync(a.Staff)).Roles == "admin", Because("A が、1人の操作で自分の職種を増やした"));
        Assert.True((await RolesOfAsync(_people[3].Staff)).Roles == "physician", Because("D の職種が、1人の操作で変わった"));
        foreach (var other in _people.Skip(1))
            Assert.True(!(other.PasswordFrom == a && other.PasswordFromUntil > Clock.GetUtcNow() && other.FactorFrom == a), Because($"{other.Name} のパスワードと鍵の両方が、A の手にある"));
        // この列の申請は、兼務を許しているときに無効の医師を戻すものを除いて、すべて守る変更
        var requests = (await RequestsAsync(_tenant)).ToDictionary(r => r.Id);
        foreach (var row in (await DecisionsAsync(_tenant)).Where(r => r.Outcome == "approved"))
            Assert.True(_dual && requests[row.RequestId].Kind == "reactivate" && requests[row.RequestId].StaffId == _people[3].Staff.StaffId, Because("守る変更が、1人の操作だけで承認された"));
        await CheckInvariantsAsync();
    }

    // ---- (2) 3人全員が操作する ----

    [Theory]
    [InlineData(8432, false)]
    [InlineData(8433, false)]
    [InlineData(8432, true)]
    [InlineData(8433, true)]
    [Trait("Req", "SA-30")]
    [Trait("Req", "SA-6")]
    [Trait("Req", "SA-14")]
    public async Task SA30_any_order_of_requests_approvals_and_account_operations_keeps_the_invariants(int seed, bool dual)
    {
        await SeedAsync(seed, dual);
        var random = new Random(seed);
        var (a, b, c, d) = (_people[0], _people[1], _people[2], _people[3]);

        // 守りたい順番：申請 → 申請者を止める → 資格情報を替える → 解く → 別の人が承認しようとする（断られる）
        (string, Member, Member)[] planned =
        [
            ("disable", a, c), ("suspend", b, a), ("reset", b, a), ("resume", b, a), ("approve", c, c), ("reject", b, c),
            ("disable", b, c), ("withdraw", b, c), ("disable", b, c), ("approve", c, c), ("return", b, c), ("approve", a, c), // C が自分の無効化を承認し、A が戻しを承認する
            ("suspend", a, d), ("disable", a, d), ("return", a, d), ("approve", b, d),
            ("stop-dual", a, a), ("allow-dual", a, a), ("approve", b, a), ("stop-dual", b, b), ("roles", a, d), ("approve", b, d),
            ("reset", a, d), ("enrol", b, d), ("remove", a, d), ("enrol", b, d), ("login", d, d),
        ];
        if (dual) planned = [.. planned, ("allow-dual", a, a), ("approve", b, a)]; // 乱数の列は、兼務を許した状態から始める
        _pickLast = true;
        foreach (var (operation, actor, target) in planned)
        {
            if (operation != "login") await EnsureLoginAsync(actor);
            await StepAsync(operation, actor, target, random);
            await CheckInvariantsAsync();
        }

        foreach (var operation in new[] { "suspend", "resume", "disable", "return", "roles", "approve", "reject", "withdraw", "reset", "enrol", "remove", "allow-dual", "stop-dual", "login" })
            Assert.True(_succeeded.GetValueOrDefault(operation) > 0, Because($"{operation} が1回も通っていない"));

        _pickLast = false;
        Assert.Equal(dual, (await StaffApproval.PolicyAsync(Root, _tenant.Id)).SelfApproval);
        for (var i = 0; i < Steps; i++)
        {
            var operation = EveryoneOperations[random.Next(EveryoneOperations.Length)];
            if (operation == "week")
            {
                _steps.Add(operation);
                Clock.Advance(TimeSpan.FromDays(8));
            }
            else if (operation == "login")
            {
                await LoginAsync(_people[random.Next(_people.Count)]);
            }
            else
            {
                var actor = await ActorAsync(random);
                await StepAsync(operation, actor, _people[random.Next(_people.Count)], random);
            }

            await CheckInvariantsAsync();
        }
    }

    // ---- 1つの操作 ----

    private async Task StepAsync(string operation, Member actor, Member target, Random random)
    {
        if (operation == "login")
        {
            await LoginAsync(target);
            return;
        }

        _steps.Add($"{operation}:{actor.Name}→{target.Name}");
        var admin = actor.Browser ?? throw new InvalidOperationException("操作する人がログインしていない");
        var usage = await StateAsync(target.Staff);
        var policy = await StaffApproval.PolicyAsync(Root, _tenant.Id);
        HttpResponseMessage response;
        switch (operation)
        {
            case "suspend" or "resume" or "disable" or "return":
                var status = operation switch { "suspend" => StaffUsage.Suspended, "disable" => StaffUsage.Disabled, _ => StaffUsage.Active };
                response = await StaffUsage.SendAsync(admin, target.Staff.StaffId, status, usage.Revision);
                break;
            case "demote":
                response = await PutRolesNowAsync(admin, target.Staff, target == _people[3] ? [Role.Physician] : [Role.Nurse]);
                break;
            case "grant-admin":
                response = await PutRolesNowAsync(admin, target.Staff, target == _people[3] ? [Role.Physician, Role.Admin] : [Role.Admin]);
                break;
            case "physician-to-self":
                response = await PutRolesNowAsync(admin, actor.Staff, Role.Admin, Role.Physician);
                break;
            case "roles":
                response = await PutRolesNowAsync(admin, target.Staff, _succeeded.ContainsKey("roles") ? RoleSets[random.Next(RoleSets.Length)] : [Role.Physician, Role.Nurse]);
                break;
            case "allow-dual" or "stop-dual":
                response = await StaffApproval.PutPolicyAsync(admin, operation == "allow-dual", policy.Revision);
                break;
            case "approve" or "reject" or "withdraw":
                var open = await OpenRequestsAsync();
                if (open.Count == 0) return;
                var id = _pickLast ? open[^1] : open[random.Next(open.Count)];
                var before = await SnapshotAsync();
                response = operation switch { "approve" => await StaffApproval.ApproveAsync(admin, id), "reject" => await StaffApproval.RejectAsync(admin, id), _ => await StaffApproval.WithdrawAsync(admin, id) };
                if (!response.IsSuccessStatusCode || operation != "approve") Assert.True(before == await SnapshotAsync(), Because($"断られた・承認でない {operation} で、だれかの状態が変わった"));
                break;
            case "reset":
                response = await ResetAsync(admin, target.Staff);
                break;
            case "enrol":
                response = await EnrolAsync(admin, target.Staff);
                break;
            default:
                response = await RemoveFactorAsync(admin, target.Staff);
                break;
        }

        using (response)
        {
            Assert.True((int)response.StatusCode < 500, Because($"{operation} が {(int)response.StatusCode}"));
            if (!response.IsSuccessStatusCode) return;
            _succeeded[operation] = _succeeded.GetValueOrDefault(operation) + 1;
            if (operation == "reset")
            {
                target.Credentials = target.Credentials with { Password = (string)(await JsonOf(response))!["resetCode"]! };
                target.PasswordFrom = actor;
                target.PasswordFromUntil = new DateTimeOffset((DateTime)(await StaffUsage.ScalarAsync(Root,
                    "SELECT u.temporary_until FROM access.user_account u JOIN access.staff s ON s.tenant_id = u.tenant_id AND s.user_id = u.id WHERE s.id = @s", ("s", target.Staff.StaffId)))!, TimeSpan.Zero);
            }
            else if (operation == "enrol")
            {
                target.Credentials = target.Credentials with { SecondFactorSecret = TenantExportTestBase.Base32Decode((string)(await JsonOf(response))!["secret"]!) };
                (target.HasFactor, target.FactorFrom) = (true, actor);
            }
            else if (operation == "remove")
            {
                (target.HasFactor, target.FactorFrom) = (false, null);
            }
        }
    }

    /// <summary>まだ決まっていない申請（承認できなくなったものも含む）。</summary>
    private async Task<List<Guid>> OpenRequestsAsync()
    {
        var decided = (await DecisionsAsync(_tenant)).Select(d => d.RequestId).ToHashSet();
        return [.. (await RequestsAsync(_tenant)).Select(r => r.Id).Where(id => !decided.Contains(id))];
    }

    private async Task<string> SnapshotAsync()
    {
        var parts = new List<string> { (await StaffApproval.PolicyAsync(Root, _tenant.Id)).ToString() };
        foreach (var person in _people) parts.Add($"{await RolesOfAsync(person.Staff)}{await StateAsync(person.Staff)}");
        return string.Join("/", parts);
    }

    // ---- ログイン ----

    private static async Task<bool> IsLiveAsync(Member person)
    {
        if (person.Browser is not { } browser) return false;
        using var session = await browser.GetAsync(AuthApi.Session);
        return session.StatusCode == HttpStatusCode.OK && (await JsonOf(session))?["locked"]?.GetValue<bool>() != true;
    }

    private async Task EnsureLoginAsync(Member person)
    {
        if (await IsLiveAsync(person)) return;
        await LoginAsync(person);
        Assert.True(await IsLiveAsync(person), Because($"{person.Name} がログインできない"));
    }

    private async Task LoginAsync(Member person)
    {
        if (!person.HasFactor) return; // 鍵のない人の失敗は数えられてロックになり、この試験の見方と混ざる
        if (person.PasswordFrom is not null && person.PasswordFromUntil <= Clock.GetUtcNow() + TimeSpan.FromMinutes(1)) return; // 期限の切れた仮のパスワードも同じ
        _steps.Add($"login:{person.Name}");
        var status = (await StateAsync(person.Staff)).Status;
        var (browser, code, _) = await TryLoginAsync(person.Credentials);
        if (status != StaffUsage.Active)
        {
            Assert.True(code == HttpStatusCode.Unauthorized, Because($"{status} の {person.Name} のログインが {(int)code}"));
            return;
        }

        Assert.True(code == (person.PasswordFrom is null ? HttpStatusCode.OK : HttpStatusCode.Forbidden), Because($"{person.Name} のログインが {(int)code}"));
        if (person.Staff == _people[3].Staff) _succeeded["login"] = _succeeded.GetValueOrDefault("login") + 1;
        person.Browser = browser;
        if (person.PasswordFrom is null) return;
        var renewed = $"Kakuu-Pass-{_steps.Count:0000}zz";
        using var change = await browser.PostAsync(AuthApi.ChangePassword, new { currentPassword = person.Credentials.Password, newPassword = renewed });
        Assert.True(change.IsSuccessStatusCode, Because($"パスワードの変更が {(int)change.StatusCode}"));
        person.Credentials = person.Credentials with { Password = renewed };
        person.PasswordFrom = null;
        await LoginAsync(person);
    }

    /// <summary>今、操作できる管理者を選ぶ。1人もいなければ、不変条件1が破れている。</summary>
    private async Task<Member> ActorAsync(Random random)
    {
        foreach (var person in _people.OrderBy(_ => random.Next()).ToList())
        {
            if (!(await RolesOfAsync(person.Staff)).Roles.Contains("admin", StringComparison.Ordinal) || (await StateAsync(person.Staff)).Status != StaffUsage.Active) continue;
            if (!await IsLiveAsync(person)) await LoginAsync(person);
            if (await IsLiveAsync(person)) return person;
        }

        throw new Xunit.Sdk.XunitException(Because("管理者がだれも入れない"));
    }

    // ---- いつも成り立つこと ----

    private async Task CheckInvariantsAsync()
    {
        Assert.True(await StaffUsage.UsableAdminsAsync(Root, _tenant.Id, Clock.GetUtcNow()) >= 1, Because("使える管理者がいない"));
        foreach (var person in _people)
        {
            var (state, changes) = (await StateAsync(person.Staff), await ChangesAsync(person.Staff));
            if (state.Status != StaffUsage.Active) Assert.True(await StaffUsage.LiveSessionsAsync(Root, person.Staff.StaffId) == 0, Because($"{person.Name} は {state.Status} なのに有効なセッションがある"));
            Assert.True(state.Revision == changes.Count && state.Status == (changes.Count == 0 ? StaffUsage.Active : changes[^1].After), Because($"{person.Name} の今の利用状態と履歴の最後が違う"));
            for (var n = 1; n < changes.Count; n++) Assert.True(changes[n].Before == changes[n - 1].After, Because($"{person.Name} の利用状態の履歴がつながっていない"));

            var (roles, history) = (await RolesOfAsync(person.Staff), await RoleHistoryAsync(person.Staff));
            var first = string.Join(",", person.Staff.Roles.Select(RoleNames.Of).Order(StringComparer.Ordinal));
            Assert.True(roles == (history.Count == 0 ? first : history[^1].After, history.Count), Because($"{person.Name} の今の職種と履歴の最後が違う"));
            for (var n = 0; n < history.Count; n++)
            {
                Assert.True(history[n].Before == (n == 0 ? first : history[n - 1].After), Because($"{person.Name} の職種の履歴がつながっていない"));
                Assert.True(history[n].ChangeRequestId is not null && (history[n].ApprovalKind == "self") == (history[n].ChangedBy == history[n].ApprovedBy), Because($"{person.Name} の職種の変更に、正しい承認がない"));
            }
        }

        // 不変条件6：決まった・期限が切れた・承認できなくなった申請は、承認待ちに戻らない。画面が読む口で見る
        var reader = await ReaderAsync();
        if (reader is null) return;
        var pending = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var change in await StaffApproval.ListAsync(reader))
        {
            var id = StaffApproval.IdOf(change);
            if ((string?)change["status"] != StaffApproval.Pending)
            {
                _closed.Add(id);
                continue;
            }

            Assert.True(!_closed.Contains(id), Because("承認できなくなった申請が、承認待ちに戻った"));
            var row = (await RequestsAsync(_tenant)).Single(r => r.Id == id);
            var key = $"{row.Kind}/{row.StaffId}";
            Assert.True(pending.TryAdd(key, 1), Because("同じ種類・同じ対象の承認待ちが2つある"));
        }
    }

    /// <summary>申請の一覧を読める、いま入っている管理者。ログインはしない（操作の列を変えないため）。</summary>
    private async Task<Browser?> ReaderAsync()
    {
        foreach (var person in _people)
        {
            if (person.Browser is null || !(await RolesOfAsync(person.Staff)).Roles.Contains("admin", StringComparison.Ordinal) || !await IsLiveAsync(person)) continue;
            return person.Browser;
        }

        return null;
    }
}
