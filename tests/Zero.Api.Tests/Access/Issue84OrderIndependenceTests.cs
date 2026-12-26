using System.Net;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 利用状態と資格情報の操作の順番を乱数（種を固定）で入れ替えても成り立つこと（#84 の実装A。SA-2・SA-5・SA-6・SA-13 の組み合わせ。
/// docs/specs/staff-administration.md 4.2、design-and-verification.md 3.5）。実装前の受入テスト。
/// 管理者2人と職員3人に、停止・解除・無効化（管理者への試みも含む）・再設定・2つ目の要素の登録と解除・ロックの解除・ログイン・古い版の停止の送り直し・
/// 自分を対象にした操作を並べる。1つの操作の後に、いつも次が成り立つ：
///  (1) 使える管理者が1人以上いる（不変条件1）
///  (2) 停止・無効の人に、有効なセッションがない（不変条件4）
///  (3) 今の状態と版番号が、履歴の最後の行と同じで、履歴がつながっている（不変条件5）
///  (4) 無効になった人は無効のまま、管理者は1人の操作では無効にならない（不変条件2。無効化の道の分）
///  (5) 資格情報の版は戻らない。応答に 5xx がない
///  (6) 同じ管理者が、同じ人の仮のパスワードと2つ目の要素の鍵の両方を手にしない（SA-13 の前半。もう1人の管理者が停止中でも）。
///      操作が通るか断られるかは、試験が知っている状態から先に決めて照らす（断られ続けるだけの列を、守れていると読まない）
/// 職種の変更は、実装Bで申請と承認に変わるので並べない。失敗の文には、種と操作の列だけを出す。
/// </summary>
[Trait("Issue", "84")]
public sealed class Issue84OrderIndependenceTests : Issue84UsageTestBase
{
    private const int Steps = 70;
    private static readonly string[] Operations = ["suspend", "suspend", "resume", "resume", "resume", "disable", "disable-admin", "reset", "enrol", "remove", "unlock", "login", "login", "stale-suspend", "self"];

    /// <summary>試験が知っている、いまの資格情報。</summary>
    private sealed class Member(TestStaff staff)
    {
        public TestStaff Staff { get; } = staff;

        public TestUser Credentials { get; set; } = staff.User;

        public bool HasFactor { get; set; } = true;

        public bool Temporary { get; set; }

        /// <summary>いまの仮のパスワードを出した管理者（<see cref="Temporary"/> の間だけ意味がある）。</summary>
        public Member? IssuedBy { get; set; }

        /// <summary>いまの2つ目の要素を登録した管理者（準備で作った鍵は null）。</summary>
        public Member? EnrolledBy { get; set; }

        public Browser? Browser { get; set; }

        public bool IsAdmin => Staff.Roles.Contains(Role.Admin);
    }

    private readonly Dictionary<string, int> _succeeded = [];
    private readonly List<string> _steps = [];
    private int _seed;

    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting("Zero:LoginProtection:PerSourcePermitLimit", "1000"); // ログインの回数の制限は、この試験の対象でない
        builder.UseSetting("Zero:LoginProtection:PerLoginIdPermitLimit", "1000");
    }

    private string Because(string what) => $"{what}。種 {_seed}、操作の列：{string.Join(" ", _steps)}";

    [Theory]
    [InlineData(84)]
    [InlineData(8401)]
    [InlineData(20261226)]
    [Trait("Req", "SA-2")]
    [Trait("Req", "SA-5")]
    [Trait("Req", "SA-6")]
    [Trait("Req", "SA-13")]
    public async Task SA2_SA5_SA6_SA13_any_order_of_usage_and_credential_operations_keeps_a_usable_admin_and_a_consistent_history(int seed)
    {
        _seed = seed;
        var random = new Random(seed);
        var tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");
        await SetTenantSettingAsync(tenant, "auth.idle_lock_after", "60");
        Role[][] roles = [[Role.Admin], [Role.Admin, Role.Physician], [Role.Physician], [Role.Nurse], [Role.Clerk]];
        var people = new List<Member>();
        for (var i = 0; i < roles.Length; i++) people.Add(new Member(await CreateStaffAsync(tenant, $"test-user-{i + 1:00}", $"架空 職員{i + 1}", roles[i])));
        await LoginAsync(people[0]);
        await LoginAsync(people[1]);
        var credentialRevisions = new int[people.Count];

        // 乱数だけに頼らず、守りたい順番も1つ流す：止める → 送り直す → 解く → 古い停止が届く → また止める → 無効にする
        foreach (var operation in new[] { "suspend", "resume", "stale-suspend", "suspend", "disable", "resume" }) await StepAsync(operation, people[0], people[4]);
        await CheckAsync(tenant, people, credentialRevisions);

        // もう1つ：もう1人の管理者を止めて1人になったつもりで、再設定と2つ目の要素の登録の両方を取ろうとする（後の方が断られる）→ 解いて、もう1人が登録する
        foreach (var (operation, target) in new[] { ("suspend", 1), ("reset", 3), ("enrol", 3), ("resume", 1) }) await StepAsync(operation, people[0], people[target]);
        await LoginAsync(people[1]);
        await StepAsync("enrol", people[1], people[3]);
        await LoginAsync(people[3]);
        await CheckAsync(tenant, people, credentialRevisions);
        var fixedSteps = _steps.Count;

        for (var i = 0; i < Steps; i++)
        {
            var operation = Operations[random.Next(Operations.Length)];
            if (operation == "login")
            {
                await LoginAsync(people[random.Next(people.Count - 1)]);
            }
            else
            {
                var actor = await ActorAsync(people, random);
                var target = operation switch
                {
                    "self" => actor,
                    "disable-admin" => people.First(p => p.IsAdmin && p != actor),
                    _ => people.Where(p => p != actor).ElementAt(random.Next(people.Count - 1)),
                };
                await StepAsync(operation, actor, target);
            }

            await CheckAsync(tenant, people, credentialRevisions);
        }

        // 選ばれない・断られるままの操作があると、並べたことにならない。乱数の列で断られた分は、断られるはずの状態だったことを1手ずつ照らしてある
        foreach (var operation in new[] { "suspend", "resume", "disable", "reset", "enrol", "remove", "unlock", "login" })
        {
            Assert.True(_steps.Skip(fixedSteps).Any(s => s.StartsWith(operation + ":", StringComparison.Ordinal)), Because($"{operation} が乱数の列に1回も出ていない"));
            Assert.True(_succeeded.GetValueOrDefault(operation) > 0, Because($"{operation} が1回も通っていない"));
        }
    }

    /// <summary>セッションの生きている管理者を選ぶ。いなければ、入れる管理者がログインする（不変条件1で必ずいる）。</summary>
    private async Task<Member> ActorAsync(List<Member> people, Random random)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            foreach (var admin in people.Where(p => p.IsAdmin).OrderBy(_ => random.Next()).ToList())
            {
                if (admin.Browser is { } browser)
                {
                    using var session = await browser.GetAsync(AuthApi.Session);
                    if (session.StatusCode == HttpStatusCode.OK && (await JsonOf(session))?["locked"]?.GetValue<bool>() != true) return admin;
                }
            }

            foreach (var admin in people.Where(p => p.IsAdmin)) await LoginAsync(admin);
        }

        throw new Xunit.Sdk.XunitException(Because("管理者がだれも入れない"));
    }

    private async Task LoginAsync(Member person)
    {
        if (!person.HasFactor) return; // 鍵のない人の失敗は数えられてロックになり、この試験の見方と混ざる
        _steps.Add($"login:{person.Staff.User.UserId}");
        var status = (await StateAsync(person.Staff)).Status;
        var (browser, code, body) = await TryLoginAsync(person.Credentials);
        var expected = status != StaffUsage.Active ? HttpStatusCode.Unauthorized : person.Temporary ? HttpStatusCode.Forbidden : HttpStatusCode.OK; // 仮のパスワードは 403 passwordChangeRequired
        Assert.True(code == expected, Because($"状態 {status}（仮のパスワード：{person.Temporary}）のログインが {(int)code}"));
        if (status != StaffUsage.Active) return;
        Assert.True(person.Temporary == RequiresPasswordChange(body), Because("新しいパスワードを求める答えが、仮のパスワードかどうかと合わない"));
        _succeeded["login"] = _succeeded.GetValueOrDefault("login") + 1;
        person.Browser = browser;
        if (!person.Temporary) return;
        var renewed = $"Kakuu-Pass-{_steps.Count:0000}zz";
        using var change = await browser.PostAsync(AuthApi.ChangePassword, new { currentPassword = person.Credentials.Password, newPassword = renewed });
        Assert.True(change.StatusCode == HttpStatusCode.NoContent, Because($"パスワードの変更が {(int)change.StatusCode}"));
        person.Credentials = person.Credentials with { Password = renewed };
        person.Temporary = false;
        await LoginAsync(person); // 変更の後のセッションの種類に頼らず、新しいパスワードで入り直す
    }

    private async Task StepAsync(string operation, Member actor, Member target)
    {
        _steps.Add($"{operation}:{actor.Staff.User.UserId}→{target.Staff.User.UserId}");
        var admin = actor.Browser!;
        var before = await StateAsync(target.Staff);
        using var response = operation switch
        {
            "suspend" or "self" => await StaffUsage.SendAsync(admin, target.Staff.StaffId, StaffUsage.Suspended, before.Revision),
            "resume" => await StaffUsage.SendAsync(admin, target.Staff.StaffId, StaffUsage.Active, before.Revision),
            "disable" or "disable-admin" => await StaffUsage.SendAsync(admin, target.Staff.StaffId, StaffUsage.Disabled, before.Revision),
            "stale-suspend" => await StaffUsage.SendAsync(admin, target.Staff.StaffId, StaffUsage.Suspended, before.Revision - 1),
            "reset" => await ResetAsync(admin, target.Staff),
            "enrol" => await EnrolAsync(admin, target.Staff),
            "remove" => await RemoveFactorAsync(admin, target.Staff),
            _ => await UnlockAsync(admin, target.Staff),
        };
        Assert.True((int)response.StatusCode < 500, Because($"{operation} が {(int)response.StatusCode}"));
        var after = await StateAsync(target.Staff);
        if (operation is "self" or "disable-admin")
        {
            // 管理者の無効化は、実装Bから申請（202）になる。どちらでも、1人の操作では状態が変わらないことを見る
            Assert.True(response.StatusCode == HttpStatusCode.Conflict || (operation == "disable-admin" && response.StatusCode == HttpStatusCode.Accepted), Because($"{operation} が {(int)response.StatusCode}"));
            Assert.True(before == after, Because($"断られた {operation} で状態が変わった"));
            return;
        }

        if (operation == "stale-suspend")
        {
            Assert.True(before == after, Because("古い版番号の停止で状態が変わった"));
            return;
        }

        if (operation is "suspend" or "resume" or "disable")
        {
            var moves = operation switch
            {
                "suspend" => before.Status == StaffUsage.Active,
                "resume" => before.Status == StaffUsage.Suspended,
                _ => before.Status == StaffUsage.Suspended && !target.IsAdmin,
            };
            Assert.True(moves == (before != after), Because($"状態 {before.Status} の人への {operation} で、状態が{(moves ? "変わらなかった" : "変わった")}"));
        }
        else
        {
            var refused = before.Status == StaffUsage.Disabled || operation switch
            {
                "reset" => target.HasFactor && target.EnrolledBy == actor,
                "enrol" => target.Temporary && target.IssuedBy == actor,
                _ => false,
            };
            Assert.True(refused == (response.StatusCode == HttpStatusCode.Conflict) && refused != response.IsSuccessStatusCode, Because($"状態 {before.Status} の人への {operation} が{(refused ? "断られず" : "通らず")} {(int)response.StatusCode}"));
        }

        if (!response.IsSuccessStatusCode)
        {
            Assert.True(before == after, Because($"断られた {operation} で状態か資格情報の版が変わった"));
            return;
        }

        if (operation is "suspend" or "resume" or "disable" && before == after) return; // 同じ状態への要求（答えは設計メモにない）
        _succeeded[operation] = _succeeded.GetValueOrDefault(operation) + 1;
        switch (operation)
        {
            case "reset":
                target.Credentials = target.Credentials with { Password = (string)(await JsonOf(response))!["resetCode"]! };
                target.Temporary = true;
                target.IssuedBy = actor;
                break;
            case "enrol":
                target.Credentials = target.Credentials with { SecondFactorSecret = TenantExportTestBase.Base32Decode((string)(await JsonOf(response))!["secret"]!) };
                target.HasFactor = true;
                target.EnrolledBy = actor;
                break;
            case "remove":
                target.HasFactor = false;
                target.EnrolledBy = null;
                break;
        }
    }

    private async Task CheckAsync(TestTenant tenant, List<Member> people, int[] credentialRevisions)
    {
        Assert.True(await StaffUsage.UsableAdminsAsync(Root, tenant.Id) >= 1, Because("使える管理者がいない"));
        for (var i = 0; i < people.Count; i++)
        {
            var staff = people[i].Staff;
            var state = await StateAsync(staff);
            var changes = await ChangesAsync(staff);
            if (state.Status != StaffUsage.Active) Assert.True(await StaffUsage.LiveSessionsAsync(Root, staff.StaffId) == 0, Because($"{staff.User.UserId} は {state.Status} なのに有効なセッションがある"));
            Assert.True(state.Revision == changes.Count && state.Status == (changes.Count == 0 ? StaffUsage.Active : changes[^1].After), Because($"{staff.User.UserId} の今の状態と履歴の最後が違う"));
            for (var n = 0; n < changes.Count; n++)
                Assert.True(changes[n].Revision == n + 1 && changes[n].Before == (n == 0 ? StaffUsage.Active : changes[n - 1].After), Because($"{staff.User.UserId} の履歴がつながっていない"));
            Assert.True(changes.Count == 0 || changes.Take(changes.Count - 1).All(c => c.After != StaffUsage.Disabled), Because($"{staff.User.UserId} が無効から戻った"));
            Assert.True(!people[i].IsAdmin || state.Status != StaffUsage.Disabled, Because($"管理者 {staff.User.UserId} が1人の操作で無効になった"));
            Assert.True(state.CredentialRevision >= credentialRevisions[i], Because($"{staff.User.UserId} の資格情報の版が戻った"));
            credentialRevisions[i] = state.CredentialRevision;
        }
    }
}
