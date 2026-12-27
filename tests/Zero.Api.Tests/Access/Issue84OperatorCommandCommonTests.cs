using Microsoft.Extensions.Configuration;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 運用者の4つのコマンド（解除・復旧・無効化・戻し）に共通の決まり（#84 の実装D。docs/specs/staff-administration.md 12・13・16節、SA-42）。実装前の受入テスト。
/// 監査に system で残って番号と日時が出ること、理由と引数の形、別の医療機関が変わらないこと、途中で失敗したら何も残らないこと、職員の操作と1つずつになることを、コマンドごとに見る。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
public sealed class Issue84OperatorCommandCommonTests : Issue84OperatorTestBase
{
    /// <summary>通るはずのコマンド1つ。<see cref="Args"/> は理由の前まで。</summary>
    private sealed record Case(Admins W, TestStaff Target, string[] Args, string Input, string? UsageAction);

    /// <summary>
    /// B は A に止められ、看護師1はロックされ、看護師2は A に無効にされている。コマンドの対象は、戻す・無効にする・解くのそれぞれに合う人。
    /// </summary>
    private async Task<Case> ArrangeAsync(string command)
    {
        var w = await TwoAdminsAsync();
        var (_, locked) = await LoggedInAsync(w.Tenant, "test-nurse-01", Role.Nurse);
        var disabled = await NurseAsync(w.Tenant, 2);
        await SuspendOkAsync(w.A, w.BStaff);
        await DisableOkAsync(w.A, disabled);
        await LockByFailuresAsync(locked.User);
        var target = command switch { StaffOperator.Unlock => locked, StaffOperator.Reactivate => disabled, _ => w.BStaff };
        string[] args = [command, w.Tenant.Code, target.User.UserId, .. command == StaffOperator.Recover ? ["--suspend", w.AStaff.User.UserId] : Array.Empty<string>()];
        return new Case(w, target, args, (command == StaffOperator.Recover ? StaffOperator.Temporary : target.User.UserId) + "\n",
            command switch { StaffOperator.Disable => "staff.disabled", StaffOperator.Reactivate => "staff.reactivated", _ => null });
    }

    private Task<(int Exit, string Output)> RunAsync(Case c) => StaffOperator.RunAsync(Root, c.Input, [.. c.Args, "--reason", StaffOperator.Reason]);

    [Theory]
    [InlineData(StaffOperator.Unlock)]
    [InlineData(StaffOperator.Recover)]
    [InlineData(StaffOperator.Disable)]
    [InlineData(StaffOperator.Reactivate)]
    [Trait("Req", "SA-42")]
    [Trait("Req", "SA-9")]
    public async Task SA42_the_command_is_audited_as_the_system_and_touches_only_the_named_person_of_the_named_clinic(string command)
    {
        // 別の医療機関に、同じ利用者IDの人が同じ状態でいる
        var c = await ArrangeAsync(command);
        var other = await CreateTenantAsync(OtherClinic, "架空八五医院");
        var (there, _) = await LoggedInAsync(other, "test-admin-09", Role.Admin);
        var twin = await CreateStaffAsync(other, c.Target.User.UserId, "架空 同名", [.. c.Target.Roles]);
        if (command == StaffOperator.Unlock) await LockByFailuresAsync(twin.User);
        else await SuspendOkAsync(there, twin);
        if (command == StaffOperator.Reactivate) await DisableOkAsync(there, twin);
        var bystander = await CreateStaffAsync(c.W.Tenant, "test-clerk-01", "架空 事務一", Role.Clerk);
        var (otherBefore, bystanderBefore) = (await SnapshotAsync(other), await StaffUsage.CredentialsAsync(Root, bystander.StaffId));

        var (exit, output) = await RunAsync(c);

        Assert.True(exit == 0, output);
        if (c.UsageAction is null) await StaffOperator.AssertActionAuditedAsync(Root, c.Target, command, output);
        else await StaffOperator.AssertAuditedAsync(Root, c.W.Tenant, c.UsageAction, (await ChangesAsync(c.Target))[^1].Id, output);
        Assert.Equal(c.UsageAction is null ? 1 : 0, (await StaffOperator.ActionsAsync(Root, c.W.Tenant)).Count); // 無効化・戻しの理由は、利用状態の履歴にある
        Assert.Equal(0L, await StaffUsage.ScalarAsync(Root, "SELECT count(*) FROM audit.audit_entry x WHERE strpos(to_jsonb(x)::text, @m) > 0", ("m", StaffOperator.ReasonMark))); // 理由は監査に入れない（13節）
        Assert.Equal(otherBefore, await SnapshotAsync(other));
        Assert.Equal((StaffUsage.Active, bystanderBefore), ((await StateAsync(bystander)).Status, await StaffUsage.CredentialsAsync(Root, bystander.StaffId)));
    }

    [Theory]
    [InlineData(StaffOperator.Unlock)]
    [InlineData(StaffOperator.Recover)]
    [Trait("Req", "SA-42")]
    public async Task SA42_the_reason_is_kept_every_time_even_when_nobody_was_locked_or_stopped(string command)
    {
        // 利用状態もロックも変わらないと、ほかの履歴には何も残らない。頼んだ人と本人確認の方法（理由）が、使うたびに残る（21.5節の2）
        var (tenant, _, admin) = await OneAdminAsync();
        string[] reasons = ["1回目の理由（試験）", "2回目の理由（試験）"];
        foreach (var reason in reasons)
        {
            var (exit, output) = await StaffOperator.RunAsync(Root, command == StaffOperator.Recover ? StaffOperator.Temporary + "\n" : "", command, tenant.Code, admin.User.UserId, "--reason", reason);
            Assert.True(exit == 0, output);
            await StaffOperator.AssertActionAuditedAsync(Root, admin, command, output, reason);
        }

        Assert.Equal(reasons, (await StaffOperator.ActionsAsync(Root, tenant)).Select(r => r.Reason));
        Assert.Equal(2, await AuditCountAsync(tenant, command == StaffOperator.Recover ? StaffOperator.RecoveredAction : StaffOperator.UnlockedAction));
        Assert.Empty(await ChangesAsync(admin));
        Assert.Equal(StaffUsage.Active, (await StateAsync(admin)).Status);
    }

    [Theory]
    [InlineData(StaffOperator.Unlock)]
    [InlineData(StaffOperator.Recover)]
    [InlineData(StaffOperator.Disable)]
    [InlineData(StaffOperator.Reactivate)]
    [Trait("Req", "SA-42")]
    public async Task SA42_without_a_usable_reason_or_with_arguments_it_does_not_know_the_command_changes_nothing(string command)
    {
        var c = await ArrangeAsync(command);
        var before = await SnapshotAsync(c.W.Tenant);
        string[] reason = ["--reason", StaffOperator.Reason];
        string[][] mistakes =
        [
            c.Args, [.. c.Args, "--reason"], [.. c.Args, "--reason", ""], [.. c.Args, "--reason", " \t "], [.. c.Args, "--reason", new string('長', 501)], [.. c.Args, "--reason", "壊れた\ud800文字"],
            [.. c.Args, "--force", .. reason], [.. c.Args, "extra", .. reason], [.. c.Args, .. reason, "extra"], // 知らない引数を読み飛ばさない
            [command], [command, c.W.Tenant.Code], [command, c.W.Tenant.Code, .. reason], [command, "kakuu-99", .. c.Args[2..], .. reason], [command, "", .. c.Args[2..], .. reason],
        ];
        foreach (var (args, number) in mistakes.Select((m, i) => (m, i)))
        {
            var (exit, _) = await StaffOperator.RunAsync(Root, c.Input, args);
            Assert.True(exit == 1, $"{number} 番目の誤った引数が {exit} で終わった");
            Assert.True(before == await SnapshotAsync(c.W.Tenant), $"{number} 番目の誤った引数で、何かが変わった");
        }

        var (ok, output) = await RunAsync(c); // 対照：正しい形なら通る
        Assert.True(ok == 0, output);
    }

    [Theory]
    [InlineData(StaffOperator.Unlock)]
    [InlineData(StaffOperator.Recover)]
    [InlineData(StaffOperator.Disable)]
    [InlineData(StaffOperator.Reactivate)]
    [Trait("Req", "SA-42")]
    public async Task SA42_when_the_audit_cannot_be_written_nothing_is_changed_and_the_command_works_when_repeated(string command)
    {
        // 監査が書けなければ、変更も取り消す（16節）。復旧では、だれかだけが止まった・戻った状態を残さない
        var c = await ArrangeAsync(command);
        var before = await SnapshotAsync(c.W.Tenant);
        await StaffOperator.BreakAuditAsync(Root);

        var (exit, output) = await RunAsync(c);

        Assert.NotEqual(0, exit);
        Assert.Equal(before, await SnapshotAsync(c.W.Tenant));
        Assert.DoesNotContain("otpauth://", output, StringComparison.Ordinal); // 残らなかった鍵を渡さない
        await StaffOperator.RepairAuditAsync(Root);
        var again = await RunAsync(c);
        Assert.True(again.Exit == 0, again.Output);
    }

    [Theory]
    [InlineData(StaffOperator.Unlock)]
    [InlineData(StaffOperator.Recover)]
    [InlineData(StaffOperator.Disable)]
    [InlineData(StaffOperator.Reactivate)]
    [Trait("Req", "SA-42")]
    [Trait("Req", "SA-31")]
    public async Task SA42_the_command_waits_for_the_lock_of_the_staff_operations_before_it_writes(string command)
    {
        var c = await ArrangeAsync(command);
        await using var gate = await StaffOperationGate.HoldAsync(Root, c.W.Tenant.Id);
        var before = await SnapshotAsync(c.W.Tenant);
        var running = Task.Run(() => RunAsync(c), Ct);

        Assert.True(await gate.WaitForWaitersAsync(1, running), "コマンドが、医療機関の勧告ロック（7.1 の1）を待たずに終わった");
        Assert.Equal(before, await SnapshotAsync(c.W.Tenant));
        await gate.ReleaseAsync();

        var (exit, output) = await running.WaitAsync(TimeSpan.FromSeconds(60), Ct);
        Assert.True(exit == 0, output);
    }

    [Theory]
    [InlineData(StaffOperator.Unlock)]
    [InlineData(StaffOperator.Recover)]
    [InlineData(StaffOperator.Disable)]
    [InlineData(StaffOperator.Reactivate)]
    [Trait("Req", "SA-42")]
    [Trait("Req", "NFR-060-2")]
    public async Task SA42_in_production_the_command_stops_when_the_connection_uses_the_password_of_the_development_database(string command)
    {
        // 接続文字列に、開発用のパスワードを足した形（IsOperatorCommand に入れ忘れると、確かめを通らずに動いてしまう）
        var c = await ArrangeAsync(command);
        var before = await SnapshotAsync(c.W.Tenant);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:ZeroMigration"] = Root.Database.OwnerConnectionString, ["ConnectionStrings:Zero"] = "Host=db;Username=zero_app_login;Password=zero_app_dev",
        }).Build();

        var exit = await OperatorCommands.TryRunAsync([.. c.Args, "--reason", StaffOperator.Reason], configuration, new TestHostEnvironment("Production"), new StringReader(c.Input), new StringWriter(), Ct);

        Assert.Equal(1, exit);
        Assert.Equal(before, await SnapshotAsync(c.W.Tenant));
    }
}
