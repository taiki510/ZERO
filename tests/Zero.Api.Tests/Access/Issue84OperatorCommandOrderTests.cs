using System.Net;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 運用者のコマンドを、画面の操作（停止・解除・無効化・戻す申請・職種の申請・承認）の間に乱数（種を固定）で挟んでも成り立つこと（#84 の実装D。
/// docs/specs/staff-administration.md 4.2 の不変条件・12節・19節の SA-30、design-and-verification.md 3.5）。実装前の受入テスト。管理者3人と医師1人の医療機関で流す。
/// どの操作の後でも、使える管理者が1人以上いて（1）、止まった人に有効なセッションがなく（4）、今の状態と履歴の最後が合い（5）、承認できなくなった申請が戻らない（6）。
/// コマンドが通るか断られるかは、12節の表から試験の中で先に決めて、実際と比べる。終わりに、書き出し → 取り込みの往復をする（HZ-808）。
/// 資格情報の API の操作と時計を進めることは並べない（コマンドは本物の時計で動き、試験の時計とずれるため）。登録・再設定などの並びは Issue84ApprovalOrderIndependenceTests が見る。
/// 失敗の文には、種と操作の列だけを出す。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
public sealed class Issue84OperatorCommandOrderTests : Issue84OperatorTestBase
{
    private const int Steps = 50;

    // 1回以上起きたことを確かめる、コマンドの場面（操作の名前だけでは分からないもの）
    private const string DisableAgain = "すでに無効の人の無効化";
    private const string DisableActiveNonAdmin = "管理者でない有効な人の無効化";
    private const string RecoverWithStopped = "すでに止まっている人を --suspend に付けた復旧：";

    private static readonly string[] Operations =
    [
        "suspend", "suspend", "resume", "disable", "return", "roles", "roles", "approve", "approve", "approve",
        StaffOperator.Disable, StaffOperator.Reactivate, StaffOperator.Reactivate, StaffOperator.Recover, StaffOperator.Recover, StaffOperator.Unlock,
    ];

    private static readonly Role[][] RoleSets = [[Role.Admin], [Role.Admin, Role.Physician], [Role.Physician], [Role.Nurse], [Role.Clerk, Role.Nurse]];

    private sealed class Member(TestStaff staff)
    {
        public TestStaff Staff { get; } = staff;

        public TestUser Credentials { get; set; } = staff.User;

        public Browser? Browser { get; set; }

        public string Name => Staff.User.UserId;
    }

    private readonly List<string> _steps = [];
    private readonly HashSet<string> _succeeded = [];
    private readonly HashSet<Guid> _closed = [];
    private TestTenant _tenant = null!;
    private readonly List<Member> _people = [];
    private int _seed;

    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting("Zero:LoginProtection:PerSourcePermitLimit", "1000"); // ログインの回数の制限は、この試験の対象でない
        builder.UseSetting("Zero:LoginProtection:PerLoginIdPermitLimit", "1000");
    }

    private string Because(string what) => $"{what}。種 {_seed}、操作の列：{string.Join(" ", _steps)}";

    [Theory]
    [InlineData(8440, false)]
    [InlineData(8441, false)]
    [InlineData(8440, true)]
    [InlineData(8441, true)]
    [Trait("Req", "SA-30")]
    [Trait("Req", "SA-40")]
    [Trait("Req", "SA-70")]
    public async Task SA30_operator_commands_in_any_order_keep_the_invariants_and_the_clinic_can_still_be_exported_and_imported(int seed, bool dual)
    {
        _seed = seed;
        _tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");
        await SetTenantSettingAsync(_tenant, "auth.idle_lock_after", "60");
        foreach (var (id, role) in new[] { ("test-admin-01", Role.Admin), ("test-admin-02", Role.Admin), ("test-admin-03", Role.Admin), ("test-doctor-01", Role.Physician) })
            _people.Add(new Member(await CreateStaffAsync(_tenant, id, "架空 " + id, role)));
        if (dual) await AllowSelfApprovalAsync(_tenant);
        var random = new Random(seed);
        var (a, b, c, d) = (_people[0], _people[1], _people[2], _people[3]);

        // 守りたい順番を1つずつ：乗っ取りからの復旧 → 止めた人の無効化を承認 → また戻す → 運用者が無効化 → また戻す。医師の誤った無効化 → 運用者が戻す。最後の1人は無効にできない
        foreach (var (operation, actor, target) in new[]
                 {
                     ("suspend", a, b), (StaffOperator.Recover, a, b), ("disable", b, a), ("approve", c, a), (StaffOperator.Recover, a, b), (StaffOperator.Disable, b, a), (StaffOperator.Reactivate, b, a), (StaffOperator.Unlock, b, a), (StaffOperator.Recover, a, a),
                     ("suspend", b, a), (StaffOperator.Recover, a, c), (StaffOperator.Disable, b, a), (StaffOperator.Recover, a, a),
                     ("suspend", b, d), ("disable", b, d), ("return", b, d), (StaffOperator.Reactivate, b, d), (StaffOperator.Unlock, b, d), ("roles", b, d), (StaffOperator.Disable, b, d), (StaffOperator.Reactivate, b, d),
                     ("suspend", b, a), ("suspend", b, c), (StaffOperator.Disable, a, b), ("resume", b, c),
                 }) await StepAsync(operation, actor, target, random, true);
        foreach (var operation in new[] { "suspend", "resume", "disable", "return", "roles", "approve", StaffOperator.Disable, StaffOperator.Reactivate, StaffOperator.Recover, StaffOperator.Unlock,
                     DisableAgain, DisableActiveNonAdmin, RecoverWithStopped + StaffUsage.Suspended, RecoverWithStopped + StaffUsage.Disabled })
            Assert.True(_succeeded.Contains(operation), Because($"{operation} が1回も通っていない"));

        for (var i = 0; i < Steps; i++)
        {
            var operation = Operations[random.Next(Operations.Length)];
            var actor = operation == StaffOperator.Recover ? _people[random.Next(_people.Count)] : await ActorAsync(random); // 復旧では、一緒に止める人。だれでも、どの状態でもよい
            await StepAsync(operation, actor, _people[random.Next(_people.Count)], random, false);
        }

        await StaffRoundTrip.VerifyAsync(Root.Database, Clock, _tenant, Because);
    }

    /// <summary><paramref name="actor"/> は、画面の操作ではその管理者。`--recover-admin` では、一緒に止める人（対象と同じなら付けない）。</summary>
    private async Task StepAsync(string operation, Member actor, Member target, Random random, bool planned)
    {
        _steps.Add($"{operation}:{actor.Name}→{target.Name}");
        var (state, roles) = (await StateAsync(target.Staff), (await RolesOfAsync(target.Staff)).Roles);
        if (operation.StartsWith("--", StringComparison.Ordinal))
        {
            await CommandAsync(operation, actor, target, state, roles);
        }
        else
        {
            await EnsureLoginAsync(actor);
            var admin = actor.Browser!;
            HttpResponseMessage response;
            if (operation == "approve")
            {
                var decided = (await DecisionsAsync(_tenant)).Select(r => r.RequestId).ToHashSet();
                var open = (await RequestsAsync(_tenant)).Where(r => !decided.Contains(r.Id)).ToList();
                if (open.Count == 0) return;
                response = await StaffApproval.ApproveAsync(admin, planned ? open[^1].Id : open[random.Next(open.Count)].Id);
            }
            else if (operation == "roles") response = await PutRolesNowAsync(admin, target.Staff, planned ? [Role.Nurse, Role.Physician] : RoleSets[random.Next(RoleSets.Length)]);
            else response = await StaffUsage.SendAsync(admin, target.Staff.StaffId, operation switch { "suspend" => StaffUsage.Suspended, "disable" => StaffUsage.Disabled, _ => StaffUsage.Active }, state.Revision);

            using (response)
            {
                Assert.True((int)response.StatusCode < 500, Because($"{operation} が {(int)response.StatusCode}"));
                if (response.IsSuccessStatusCode) _succeeded.Add(operation);
            }
        }

        await CheckInvariantsAsync();
    }

    private async Task CommandAsync(string command, Member other, Member target, UsageState state, string roles)
    {
        var suspend = command == StaffOperator.Recover && other != target ? other : null; // すでに停止・無効の人も付ける
        var otherBefore = await StateAsync(other.Staff);
        var stays = 0L;
        foreach (var person in _people.Where(p => p != target))
            if (IsAdmin((await RolesOfAsync(person.Staff)).Roles) && (await StateAsync(person.Staff)).Status == StaffUsage.Active) stays++;
        var expected = command switch
        {
            StaffOperator.Disable => state.Status == StaffUsage.Disabled || stays > 0, // すでに無効なら、何も変えずに通る
            StaffOperator.Reactivate => state.Status == StaffUsage.Disabled && !IsAdmin(roles),
            StaffOperator.Recover => IsAdmin(roles),
            _ => state.Status == StaffUsage.Active,
        };
        var before = await StaffOperator.SnapshotAsync(Root, _tenant.Id);

        var (exit, output) = command == StaffOperator.Recover
            ? await StaffOperator.RecoverAsync(Root, target.Staff, StaffOperator.Temporary, suspend is null ? [] : [suspend.Staff])
            : await StaffOperator.ConfirmedAsync(Root, command, _tenant, target.Name);

        Assert.True(exit == (expected ? 0 : 1), Because($"{command} が {exit}（通るはず：{expected}）"));
        var alreadyDisabled = command == StaffOperator.Disable && state.Status == StaffUsage.Disabled;
        if (alreadyDisabled) _succeeded.Add(DisableAgain);
        if (!expected || alreadyDisabled)
        {
            Assert.True(before == await StaffOperator.SnapshotAsync(Root, _tenant.Id), Because($"断られた・すでに求めた状態だった {command} で、何かが変わった"));
            return;
        }

        _succeeded.Add(command);
        if (command == StaffOperator.Disable && state.Status == StaffUsage.Active && !IsAdmin(roles)) _succeeded.Add(DisableActiveNonAdmin);
        if (command != StaffOperator.Recover) return;
        target.Credentials = target.Staff.User with { Password = StaffOperator.Temporary, SecondFactorSecret = TenantExportTestBase.Base32Decode(StaffOperator.KeyOf(output)) };
        (target.Browser, target.Credentials) = await ComeBackAsync(target.Credentials);
        if (suspend is null) return;
        var stopped = otherBefore.Status == StaffUsage.Active ? otherBefore with { Status = StaffUsage.Suspended, Revision = otherBefore.Revision + 1 } : otherBefore; // すでに止まっていた人は、何も変わらない
        Assert.True(stopped == await StateAsync(suspend.Staff), Because($"一緒に止める {suspend.Name} が {stopped.Status}（版 {stopped.Revision}）になっていない"));
        if (otherBefore.Status != StaffUsage.Active) _succeeded.Add($"{RecoverWithStopped}{otherBefore.Status}");
    }

    private static bool IsAdmin(string roles) => roles.Split(',').Contains("admin", StringComparer.Ordinal);

    private async Task EnsureLoginAsync(Member person)
    {
        if (person.Browser is not null && await SessionStatusAsync(person.Browser) == HttpStatusCode.OK) return;
        var (browser, status, _) = await TryLoginAsync(person.Credentials);
        Assert.True(status == HttpStatusCode.OK, Because($"{person.Name} のログインが {(int)status}"));
        person.Browser = browser;
    }

    /// <summary>今、操作できる管理者を選ぶ。1人もいなければ、不変条件1が破れている。</summary>
    private async Task<Member> ActorAsync(Random random)
    {
        foreach (var person in _people.OrderBy(_ => random.Next()).ToList())
            if (IsAdmin((await RolesOfAsync(person.Staff)).Roles) && (await StateAsync(person.Staff)).Status == StaffUsage.Active) return person;
        throw new Xunit.Sdk.XunitException(Because("操作できる管理者がいない"));
    }

    private async Task CheckInvariantsAsync()
    {
        Assert.True(await StaffUsage.UsableAdminsAsync(Root, _tenant.Id, Clock.GetUtcNow()) >= 1, Because("使える管理者がいない"));
        foreach (var person in _people)
        {
            var (state, changes) = (await StateAsync(person.Staff), await ChangesAsync(person.Staff));
            if (state.Status != StaffUsage.Active) Assert.True(await StaffUsage.LiveSessionsAsync(Root, person.Staff.StaffId) == 0, Because($"{person.Name} は {state.Status} なのに有効なセッションがある"));
            Assert.True(state.Revision == changes.Count && state.Status == (changes.Count == 0 ? StaffUsage.Active : changes[^1].After), Because($"{person.Name} の今の利用状態と履歴の最後が違う"));
            for (var n = 1; n < changes.Count; n++) Assert.True(changes[n].Before == changes[n - 1].After, Because($"{person.Name} の利用状態の履歴がつながっていない"));
        }

        var reader = _people.FirstOrDefault(p => p.Browser is not null);
        foreach (var person in _people)
            if (person.Browser is not null && IsAdmin((await RolesOfAsync(person.Staff)).Roles) && await SessionStatusAsync(person.Browser) == HttpStatusCode.OK) reader = person;
        if (reader?.Browser is null || !IsAdmin((await RolesOfAsync(reader.Staff)).Roles) || await SessionStatusAsync(reader.Browser) != HttpStatusCode.OK) return;
        foreach (var change in await StaffApproval.ListAsync(reader.Browser))
        {
            var id = StaffApproval.IdOf(change);
            if ((string?)change["status"] != StaffApproval.Pending) _closed.Add(id);
            else Assert.True(!_closed.Contains(id), Because("承認できなくなった申請が、承認待ちに戻った"));
        }
    }
}
