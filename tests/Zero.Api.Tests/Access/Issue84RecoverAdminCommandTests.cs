using System.Net;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 運用者が管理者を戻すコマンド `--recover-admin`（#84 の実装D。docs/specs/staff-administration.md 12節、SA-40、SA-42 の秘密の扱い）。実装前の受入テスト。
/// 唯一の管理者が入れなくなった診療所と、乗っ取られた管理者が動き続けている診療所を、記録の残る形で戻せることを見る。
/// どのコマンドにも共通の決まり（監査、理由、別の医療機関、途中で止まる）は Issue84OperatorCommandCommonTests が見る。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
public sealed class Issue84RecoverAdminCommandTests : Issue84OperatorTestBase
{
    // ---- 入れなくなった管理者を戻す ----

    [Theory]
    [InlineData("lost-the-phone")]
    [InlineData("locked-by-failures")]
    [InlineData("suspended")]
    [InlineData("without-a-second-factor")]
    [InlineData("disabled")]
    [Trait("Req", "SA-40")]
    public async Task SA40_the_only_admin_comes_back_with_a_new_password_and_key_and_nothing_from_before_works(string state)
    {
        var (tenant, browser, admin) = await OneAdminAsync();
        if (state == "locked-by-failures") await LockByFailuresAsync(admin.User);
        if (state is "suspended" or "without-a-second-factor" or "disabled")
        {
            // 止めた・外したのは、その後にいなくなった管理者 C
            var (c, cStaff) = await ThirdAdminAsync(tenant);
            if (state == "suspended") await SuspendOkAsync(c, admin);
            else if (state == "disabled") await StaffUsage.DisableByOperatorInDbAsync(Root, admin.StaffId);
            else
            {
                using var removed = await RemoveFactorAsync(c, admin);
                Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
            }

            await StaffUsage.DisableByOperatorInDbAsync(Root, cStaff.StaffId);
        }

        var before = await StateAsync(admin);
        var changes = (await ChangesAsync(admin)).Count;
        var roles = await RolesOfAsync(admin);

        var (recovered, output) = await StaffOperator.RecoverOkAsync(Root, admin);

        // 前のセッション・パスワード・鍵は、どの組でも使えない
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(browser));
        Assert.Equal(0, await StaffUsage.LiveSessionsAsync(Root, admin.StaffId));
        await AssertCannotLoginAsync(admin.User, "前のパスワードと前の鍵");
        await AssertCannotLoginAsync(admin.User with { SecondFactorSecret = recovered.SecondFactorSecret }, "前のパスワードと新しい鍵");
        await AssertCannotLoginAsync(admin.User with { Password = StaffOperator.Temporary }, "新しいパスワードと前の鍵");

        var after = await StateAsync(admin);
        var returned = before.Status != StaffUsage.Active;
        Assert.Equal((StaffUsage.Active, before.Revision + (returned ? 1 : 0)), (after.Status, after.Revision));
        Assert.True(after.CredentialRevision > before.CredentialRevision, "資格情報の版が進んでいない"); // 前に出していた申請を承認できなくするため（4.3 の順4）
        Assert.Equal(roles, await RolesOfAsync(admin)); // 職種は変えない
        Assert.Equal(changes + (returned ? 1 : 0), (await ChangesAsync(admin)).Count); // 有効のままだった人の履歴に、変わっていない行を足さない
        await StaffOperator.AssertAuditedAsync(Root, tenant, "admin.recovered", await UserIdOf(admin), output);
        if (returned)
        {
            var change = await StaffOperator.AssertLastChangeByOperatorAsync(Root, admin, before.Status, StaffUsage.Active);
            await StaffOperator.AssertAuditedAsync(Root, tenant, state == "disabled" ? "staff.reactivated" : "staff.resumed", change.Id, null);
        }

        // 本人が入り、管理者の仕事ができる
        var (back, _) = await ComeBackAsync(recovered);
        Assert.Empty(await StaffApproval.ListAsync(back));
        await SuspendOkAsync(back, await NurseAsync(tenant));
    }

    [Fact]
    [Trait("Req", "SA-40")]
    public async Task SA40_running_the_command_twice_leaves_only_the_second_password_and_key_working()
    {
        // 鍵を写し損ねた・仮のパスワードの期限が切れたときに、もう一度出せる
        var (_, _, admin) = await OneAdminAsync();
        var (first, _) = await StaffOperator.RecoverOkAsync(Root, admin);
        var (second, _) = await StaffOperator.RecoverOkAsync(Root, admin);
        Assert.NotEqual(first.SecondFactorSecret, second.SecondFactorSecret);

        await AssertCannotLoginAsync(first, "1回目に出した鍵");
        await ComeBackAsync(second);
        Assert.Empty(await ChangesAsync(admin));
    }

    [Fact]
    [Trait("Req", "SA-40")]
    [Trait("Req", "SA-42")]
    public async Task SA42_the_password_is_never_shown_the_key_is_shown_once_and_neither_is_kept_in_a_record()
    {
        var w = await TwoAdminsAsync();
        await SuspendOkAsync(w.A, w.BStaff);

        var (_, output) = await StaffOperator.RecoverOkAsync(Root, w.BStaff, w.AStaff);

        Assert.DoesNotContain(StaffOperator.Temporary, output, StringComparison.Ordinal);
        var key = StaffOperator.KeyOf(output);
        Assert.Equal(2, output.Split(key).Length); // ちょうど1回
        Assert.Contains("--rm", output, StringComparison.Ordinal); // 鍵がコンテナの記録に残ることへの注意（--create-initial-admin と同じ）
        foreach (var table in new[] { "audit.audit_entry", "access.auth_event", "access.user_usage_change", "access.second_factor_change", "access.password_reset" })
        {
            foreach (var secret in new[] { StaffOperator.Temporary, key })
#pragma warning disable CA2100 // 表の名前は、上の定数だけ
                Assert.Equal(0L, await StaffUsage.ScalarAsync(Root, $"SELECT count(*) FROM {table} x WHERE strpos(to_jsonb(x)::text, @s) > 0", ("s", secret)));
#pragma warning restore CA2100
        }

        Assert.DoesNotContain(Logs.Lines, l => l.Contains(StaffOperator.Temporary, StringComparison.Ordinal) || l.Contains(key, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "SA-40")]
    public async Task SA40_the_new_key_is_kept_in_the_second_factor_history_as_issued_by_the_operator_even_with_the_longest_reason()
    {
        // 本人への知らせ（9節、実装E）は、この表から作る。ここに残さないと、運用者が鍵を替えたことが本人に伝わらない（#1312 のセキュリティの推奨）。
        // 理由は500文字まで、この表の本人確認の方法は200文字までなので、長い理由でも断らない
        var (tenant, _, admin) = await OneAdminAsync();
        var (exit, output) = await StaffOperator.RunAsync(Root, StaffOperator.Temporary + "\n", StaffOperator.Recover, tenant.Code, admin.User.UserId, "--reason", new string('長', 500));
        Assert.True(exit == 0, output);

        var change = Assert.Single(await StaffRegistration.SecondFactorChangesAsync(Root, tenant.Id));
        Assert.Equal((await UserIdOf(admin), StaffRegistration.ReEnrolled, (Guid?)null), (change.UserId, change.Kind, change.ChangedBy));
    }

    // ---- 動いている乗っ取りから戻す ----

    [Fact]
    [Trait("Req", "SA-40")]
    public async Task SA40_requests_of_the_attacker_waiting_behind_the_command_are_all_refused_and_B_stays_back()
    {
        // A（乗っ取られた管理者）が B を止め、止め直す要求を送り続けている。戻すことと止めることが別々のトランザクションなら、間に A の要求が入る
        var w = await TwoAdminsAsync();
        await SuspendOkAsync(w.A, w.BStaff);
        var revision = (await StateAsync(w.BStaff)).Revision;

        await using var gate = await StaffOperationGate.HoldAsync(Root, w.Tenant.Id);
        var command = Task.Run(() => StaffOperator.RecoverOkAsync(Root, w.BStaff, w.AStaff), Ct);
        Assert.True(await gate.WaitForWaitersAsync(1, command), "コマンドが、医療機関の勧告ロックを待たずに終わった");
        var attacks = new List<Task<HttpResponseMessage>>();
        foreach (var send in new Func<Browser, Task<HttpResponseMessage>>[]
                 {
                     a => StaffUsage.SendAsync(a, w.BStaff.StaffId, StaffUsage.Suspended, revision + 1), // 戻った後の版番号を当てて、止め直す
                     a => ResetAsync(a, w.BStaff), a => RemoveFactorAsync(a, w.BStaff),
                 })
        {
            attacks.Add(send(w.A.CopyCookies()));
            Assert.True(await gate.WaitForWaitersAsync(attacks.Count + 1, attacks[^1]), "A の要求が、医療機関の勧告ロックを待たずに終わった");
        }

        await gate.ReleaseAsync();
        var (recovered, _) = await command.WaitAsync(TimeSpan.FromSeconds(60), Ct);
        foreach (var attack in attacks)
        {
            using var response = await attack.WaitAsync(TimeSpan.FromSeconds(60), Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"待っていた A の要求が 403 でなく {(int)response.StatusCode}");
        }

        await AssertAttackIsOverAsync(w, recovered);
    }

    [Fact]
    [Trait("Req", "SA-40")]
    public async Task SA40_one_command_ends_the_attack_while_A_keeps_suspending_B_without_a_pause()
    {
        var w = await TwoAdminsAsync();
        await SuspendOkAsync(w.A, w.BStaff);
        var finished = false;
        var started = new TaskCompletionSource();
        var attack = Task.Run(async () =>
        {
            var afterwards = new List<HttpStatusCode>();
            while (afterwards.Count < 20)
            {
                var isAfter = Volatile.Read(ref finished); // 送り始めたとき、コマンドがもう終わっていたか
                using var response = await StaffUsage.SendAsync(w.A, w.BStaff.StaffId, StaffUsage.Suspended, (await StateAsync(w.BStaff)).Revision);
                if (isAfter) afterwards.Add(response.StatusCode);
                started.TrySetResult();
            }

            return afterwards;
        }, Ct);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(60), Ct);

        var (recovered, _) = await StaffOperator.RecoverOkAsync(Root, w.BStaff, w.AStaff);
        Volatile.Write(ref finished, true);

        Assert.All(await attack.WaitAsync(TimeSpan.FromSeconds(120), Ct), s => Assert.True((int)s >= 400, $"コマンドの後の A の要求が {(int)s}"));
        await AssertAttackIsOverAsync(w, recovered);
    }

    private async Task AssertAttackIsOverAsync(Admins w, TestUser recovered)
    {
        var stopped = await StaffOperator.AssertLastChangeByOperatorAsync(Root, w.AStaff, StaffUsage.Active, StaffUsage.Suspended);
        await StaffOperator.AssertAuditedAsync(Root, w.Tenant, "staff.suspended", stopped.Id, null);
        Assert.Equal(0, await StaffUsage.LiveSessionsAsync(Root, w.AStaff.StaffId));
        Assert.All(await StaffUsage.EndReasonsAsync(Root, w.AStaff.StaffId), r => Assert.Equal(StaffUsage.EndReason, r));
        await AssertCannotLoginAsync(w.AStaff.User, "止めた A");
        await StaffOperator.AssertLastChangeByOperatorAsync(Root, w.BStaff, StaffUsage.Suspended, StaffUsage.Active); // B は止め直されていない
        var (b, _) = await ComeBackAsync(recovered);
        Assert.Equal(1, await StaffUsage.UsableAdminsAsync(Root, w.Tenant.Id));
        var disabling = await RequestUsageAsync(b, w.AStaff, StaffUsage.Disabled); // A の無効化は、落ち着いてから申請できる
        Assert.Equal(StaffApproval.Pending, await StaffApproval.StatusAsync(b, disabling));
    }

    [Fact]
    [Trait("Req", "SA-40")]
    public async Task SA40_several_people_can_be_suspended_in_the_same_command()
    {
        var w = await TwoAdminsAsync();
        var (_, c) = await ThirdAdminAsync(w.Tenant);
        var (doctorBrowser, doctor) = await LoggedInAsync(w.Tenant, "test-doctor-01", Role.Physician);
        var nurse = await NurseAsync(w.Tenant);
        await SuspendOkAsync(w.A, w.BStaff);

        await StaffOperator.RecoverOkAsync(Root, w.BStaff, w.AStaff, c, doctor);

        foreach (var person in new[] { w.AStaff, c, doctor })
        {
            var change = await StaffOperator.AssertLastChangeByOperatorAsync(Root, person, StaffUsage.Active, StaffUsage.Suspended);
            await StaffOperator.AssertAuditedAsync(Root, w.Tenant, "staff.suspended", change.Id, null);
            Assert.Equal(0, await StaffUsage.LiveSessionsAsync(Root, person.StaffId));
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(doctorBrowser));
        Assert.Equal(StaffUsage.Active, (await StateAsync(nurse)).Status); // 名指ししていない人は止まらない
    }

    [Fact]
    [Trait("Req", "SA-40")]
    [Trait("Req", "SA-14")]
    public async Task SA40_requests_made_before_the_recovery_by_either_admin_cannot_be_approved_afterwards()
    {
        var w = await TwoAdminsAsync();
        var (c, _) = await ThirdAdminAsync(w.Tenant);
        var byA = await RequestRolesAsync(w.A, await NurseAsync(w.Tenant), Role.Clerk);
        var byB = await RequestRolesAsync(w.B, await NurseAsync(w.Tenant, 2), Role.Clerk); // B のアカウントも、戻す前は乗っ取られていたかもしれない

        await StaffOperator.RecoverOkAsync(Root, w.BStaff, w.AStaff); // B は止まっていない。資格情報だけが替わる

        await AssertApprovalRefusedAsync(w.Tenant, c, byA, StaffApproval.RequesterChanged);
        await AssertApprovalRefusedAsync(w.Tenant, c, byB, StaffApproval.RequesterChanged);
    }

    // ---- 断る ----

    [Theory]
    [InlineData("not-an-admin")]
    [InlineData("nobody")]
    [InlineData("only-in-another-clinic")]
    [InlineData("awaiting-reissue")]
    [InlineData("suspend-the-same-person")]
    [InlineData("suspend-nobody")]
    [InlineData("suspend-somebody-of-another-clinic")]
    [InlineData("suspend-a-real-one-and-then-nobody")]
    [InlineData("suspend-without-a-value")]
    [InlineData("misspelled-suspend")]
    [InlineData("weak-password")]
    [InlineData("empty-password")]
    [Trait("Req", "SA-40")]
    public async Task SA40_a_recovery_that_cannot_be_done_exactly_as_asked_changes_nothing(string mistake)
    {
        var w = await TwoAdminsAsync();
        var other = await CreateTenantAsync(OtherClinic, "架空八五医院");
        await CreateStaffAsync(other, "only.there", "架空 管理八五", Role.Admin);
        var nurse = await NurseAsync(w.Tenant);
        await SuspendOkAsync(w.A, w.BStaff);
        if (mistake == "awaiting-reissue")
            Assert.Equal(1, await StaffUsage.ExecAsync(Root,
                "UPDATE access.user_account SET credential_status = 'awaiting_reissue', password_hash = NULL, second_factor_secret = NULL, second_factor_enrolled_by = NULL WHERE id = @u", ("u", await UserIdOf(w.BStaff))));
        var (a, b) = (w.AStaff.User.UserId, w.BStaff.User.UserId);
        string[] options = mistake switch
        {
            "suspend-the-same-person" => ["--suspend", b],
            "suspend-nobody" => ["--suspend", "nobody.at.all"],
            "suspend-somebody-of-another-clinic" => ["--suspend", "only.there"],
            "suspend-a-real-one-and-then-nobody" => ["--suspend", a, "--suspend", "nobody.at.all"], // A だけを止めて終わらない
            "suspend-without-a-value" => ["--suspend"],
            "misspelled-suspend" => ["--suspned", a], // 読み飛ばすと、A を止めないまま B だけが戻る
            _ => ["--suspend", a],
        };
        var target = mistake switch { "not-an-admin" => nurse.User.UserId, "nobody" => "nobody.at.all", "only-in-another-clinic" => "only.there", _ => b };
        var password = mistake switch { "weak-password" => "short1", "empty-password" => "", _ => StaffOperator.Temporary };
        var before = (await SnapshotAsync(w.Tenant), await SnapshotAsync(other));

        var (exit, output) = await StaffOperator.RunAsync(Root, password + "\n", [StaffOperator.Recover, w.Tenant.Code, target, .. options, "--reason", StaffOperator.Reason]);

        Assert.NotEqual(0, exit);
        Assert.Equal(before, (await SnapshotAsync(w.Tenant), await SnapshotAsync(other)));
        Assert.DoesNotContain("otpauth://", output, StringComparison.Ordinal); // 使えない鍵を渡さない
    }
}
