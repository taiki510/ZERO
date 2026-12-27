using System.Net;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 運用者が無効にする・戻すコマンド `--disable-user`・`--reactivate-user`（#84 の実装D。docs/specs/staff-administration.md 4.1・4.2・12節、SA-42・SA-43 の実装Dの分・SA-44 の断る条件）。実装前の受入テスト。
/// 戻した医師が書きかけの記録を確定できること（SA-44 の本体）は Records の Issue84ReactivatedPhysicianRecordTests が見る。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
public sealed class Issue84DisableAndReactivateCommandTests : Issue84OperatorTestBase
{
    // ---- 無効にする（SA-43） ----

    [Theory]
    [InlineData("suspended")]
    [InlineData("without-a-second-factor")]
    [InlineData("usable")] // 急に亡くなった・辞めた管理者は、止められてもいない
    [Trait("Req", "SA-43")]
    public async Task SA43_after_the_operator_disables_the_other_admin_the_dual_role_can_be_allowed(string state)
    {
        var w = await TwoAdminsAsync();
        if (state == "suspended") await SuspendOkAsync(w.A, w.BStaff);
        if (state == "without-a-second-factor")
        {
            using var removed = await RemoveFactorAsync(w.A, w.BStaff);
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        }

        var (roles, status) = (await RolesOfAsync(w.BStaff), (await StateAsync(w.BStaff)).Status);
        Task<(int Exit, string Output)> AllowAsync() =>
            StaffOperator.RunAsync(Root, w.Tenant.Code + "\n", StaffOperator.AllowSelfApproval, w.Tenant.Code, "--reason", StaffOperator.Reason);
        Assert.NotEqual(0, (await AllowAsync()).Exit); // まだ B を数える
        Assert.Equal((false, 0), await StaffApproval.PolicyAsync(Root, w.Tenant.Id));

        var output = await StaffOperator.ConfirmedOkAsync(Root, StaffOperator.Disable, w.BStaff);

        var change = await StaffOperator.AssertLastChangeByOperatorAsync(Root, w.BStaff, status, StaffUsage.Disabled);
        await StaffOperator.AssertAuditedAsync(Root, w.Tenant, "staff.disabled", change.Id, output);
        Assert.Equal(roles, await RolesOfAsync(w.BStaff)); // 職種は消さない（過去の記録の表示に使う）
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(w.B));
        Assert.Equal(0, await StaffUsage.LiveSessionsAsync(Root, w.BStaff.StaffId));
        await AssertCannotLoginAsync(w.BStaff.User, "無効にした B");
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(w.A)); // 残る人は、入ったまま

        var allowed = await AllowAsync();
        Assert.True(allowed.Exit == 0, allowed.Output);
        Assert.Equal((true, 1), await StaffApproval.PolicyAsync(Root, w.Tenant.Id));
        using var promoted = await PutRolesNowAsync(w.A, await NurseAsync(w.Tenant), Role.Nurse, Role.Admin);
        Assert.Equal(HttpStatusCode.OK, promoted.StatusCode); // 2人目の管理者を作り直せる
    }

    [Theory]
    [InlineData("nobody-else")]
    [InlineData("the-other-is-suspended")]
    [InlineData("the-other-has-no-second-factor")]
    [InlineData("the-other-has-an-expired-password")]
    [InlineData("the-other-is-disabled")]
    [Trait("Req", "SA-43")]
    [Trait("Req", "SA-6")]
    public async Task SA43_the_last_usable_admin_cannot_be_disabled_even_by_the_operator(string other)
    {
        var (tenant, a, admin) = await OneAdminAsync();
        if (other != "nobody-else")
        {
            var second = await CreateStaffAsync(tenant, "test-admin-02", "架空 管理二", Role.Admin);
            if (other == "the-other-is-suspended") await SuspendOkAsync(a, second);
            else if (other == "the-other-is-disabled") await StaffUsage.DisableByOperatorInDbAsync(Root, second.StaffId);
            else if (other == "the-other-has-an-expired-password") await ExpireTemporaryPasswordAsync(a, second, admin);
            else
            {
                using var removed = await RemoveFactorAsync(a, second);
                Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
            }
        }

        var before = await SnapshotAsync(tenant);

        var (exit, _) = await StaffOperator.ConfirmedAsync(Root, StaffOperator.Disable, tenant, admin.User.UserId);

        Assert.Equal(1, exit);
        Assert.Equal(before, await SnapshotAsync(tenant));
    }

    [Fact]
    [Trait("Req", "SA-43")]
    [Trait("Req", "SA-6")]
    public async Task SA43_the_last_usable_admin_is_checked_again_after_the_retyping_and_nobody_is_blocked_while_the_operator_types()
    {
        // B を無効にする確かめを読んでいる間に、残るはずの A が止められた。読んだ時点の条件で書くと、使える管理者が0人になる
        var w = await TwoAdminsAsync();
        var input = new DuringPrompt(() => SuspendOkAsync(w.B, w.AStaff), w.BStaff.User.UserId); // 待つ間もロックを持っていれば、この API が 503 になって落ちる

        var (exit, _) = await StaffOperator.RunAsync(Root, input, StaffOperator.Disable, w.Tenant.Code, w.BStaff.User.UserId, "--reason", StaffOperator.Reason);

        Assert.True(input.WasAsked, "打ち直しを求めずに進んだ");
        Assert.Equal(1, exit);
        Assert.Equal(new UsageState(StaffUsage.Active, 0, 0), await StateAsync(w.BStaff));
        Assert.Equal(1, await StaffUsage.UsableAdminsAsync(Root, w.Tenant.Id));
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(w.B));
    }

    [Fact]
    [Trait("Req", "SA-43")]
    [Trait("Req", "SA-42")]
    [Trait("Req", "SA-44")]
    public async Task SA43_an_active_person_who_is_not_an_admin_is_disabled_at_once_and_can_come_back_with_the_same_credentials()
    {
        // 停止を先に求めない（21.5節の4b）。押し違えても、運用者がそのまま戻せる
        var (tenant, _, _) = await OneAdminAsync();
        var (doctorBrowser, doctor) = await LoggedInAsync(tenant, "test-doctor-01", Role.Physician);

        var output = await StaffOperator.ConfirmedOkAsync(Root, StaffOperator.Disable, doctor);

        Assert.Single(await ChangesAsync(doctor));
        var change = await StaffOperator.AssertLastChangeByOperatorAsync(Root, doctor, StaffUsage.Active, StaffUsage.Disabled);
        await StaffOperator.AssertAuditedAsync(Root, tenant, "staff.disabled", change.Id, output);
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(doctorBrowser));
        Assert.Equal(0, await StaffUsage.LiveSessionsAsync(Root, doctor.StaffId));
        await AssertCannotLoginAsync(doctor.User, "無効にした医師");

        var credentials = await StaffUsage.CredentialsAsync(Root, doctor.StaffId);
        await StaffOperator.ConfirmedOkAsync(Root, StaffOperator.Reactivate, doctor);
        Assert.True(credentials == await StaffUsage.CredentialsAsync(Root, doctor.StaffId), "戻しただけで、資格情報かその版が変わった");
        await LoginAgainOkAsync(doctor.User);
    }

    [Theory]
    [InlineData("resumed")]
    [InlineData("disabled")]
    [Trait("Req", "SA-42")]
    public async Task SA42_if_the_person_was_changed_while_the_operator_is_typing_they_are_not_disabled_over_that(string meanwhile)
    {
        // 見せたのは「停止中」の人。待つ間に、停止が解かれた・別の管理者が無効にした。見せたものと違う状態の人を無効にしない
        var w = await TwoAdminsAsync();
        var nurse = await NurseAsync(w.Tenant);
        await SuspendOkAsync(w.A, nurse);
        var afterwards = "";
        var input = new DuringPrompt(async () =>
        {
            if (meanwhile == "resumed") await ResumeOkAsync(w.B, nurse);
            else await DisableOkAsync(w.B, nurse);
            afterwards = await SnapshotAsync(w.Tenant);
        }, nurse.User.UserId);

        var (exit, _) = await StaffOperator.RunAsync(Root, input, StaffOperator.Disable, w.Tenant.Code, nurse.User.UserId, "--reason", StaffOperator.Reason);

        Assert.True(input.WasAsked, "打ち直しを求めずに進んだ");
        Assert.Equal(1, exit);
        Assert.Equal(afterwards, await SnapshotAsync(w.Tenant));
        var changes = await ChangesAsync(nurse);
        Assert.Equal((2, meanwhile == "resumed" ? StaffUsage.Active : StaffUsage.Disabled, w.BStaff.User.UserId), (changes.Count, changes[^1].After, changes[^1].ChangedBy));
    }

    // ---- 戻す（SA-44） ----

    [Fact]
    [Trait("Req", "SA-44")]
    [Trait("Req", "SA-14")]
    public async Task SA44_a_person_disabled_by_mistake_comes_back_with_the_same_credentials_and_the_waiting_request_is_out_of_date()
    {
        // 兼務は許していない。別の管理者がいないので、戻す申請は承認できない
        var (tenant, a, _) = await OneAdminAsync();
        var (doctorBrowser, doctor) = await LoggedInAsync(tenant, "test-doctor-01", Role.Physician);
        await DisableOkAsync(a, doctor);
        var credentials = await StaffUsage.CredentialsAsync(Root, doctor.StaffId);
        var waiting = await RequestUsageAsync(a, doctor, StaffUsage.Active);
        var roles = await RolesOfAsync(doctor);

        var output = await StaffOperator.ConfirmedOkAsync(Root, StaffOperator.Reactivate, doctor);

        var change = await StaffOperator.AssertLastChangeByOperatorAsync(Root, doctor, StaffUsage.Disabled, StaffUsage.Active);
        await StaffOperator.AssertAuditedAsync(Root, tenant, "staff.reactivated", change.Id, output);
        Assert.DoesNotContain("otpauth://", output, StringComparison.Ordinal);
        Assert.True(credentials == await StaffUsage.CredentialsAsync(Root, doctor.StaffId), "戻しただけで、資格情報かその版が変わった");
        Assert.Equal(roles, await RolesOfAsync(doctor));
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(doctorBrowser)); // 終えたセッションは、生き返らない
        await LoginAgainOkAsync(doctor.User); // 前のパスワードと鍵
        Assert.Equal(StaffApproval.Stale, await StaffApproval.StatusAsync(a, waiting));
        Assert.Equal((false, 0), await StaffApproval.PolicyAsync(Root, tenant.Id)); // 兼務を許したことにはならない
    }

    [Theory]
    [InlineData("a-disabled-admin")]
    [InlineData("a-disabled-physician-who-is-also-an-admin")]
    [InlineData("active")]
    [InlineData("suspended")]
    [InlineData("nobody")]
    [InlineData("only-in-another-clinic")]
    [Trait("Req", "SA-44")]
    public async Task SA44_the_command_refuses_admins_and_people_who_are_not_disabled(string who)
    {
        // 管理者を、資格情報を替えずに戻さない（乗っ取られて無効にした管理者を、そのままの鍵で戻さない）
        var (tenant, a, _) = await OneAdminAsync();
        var other = await CreateTenantAsync(OtherClinic, "架空八五医院");
        var there = await CreateStaffAsync(other, "only.there", "架空 看護八五", Role.Nurse);
        await StaffUsage.DisableByOperatorInDbAsync(Root, there.StaffId);
        var person = await CreateStaffAsync(tenant, "test-person-01", "架空 職員一", who switch
        {
            "a-disabled-admin" => [Role.Admin], "a-disabled-physician-who-is-also-an-admin" => [Role.Physician, Role.Admin], _ => [Role.Physician],
        });
        if (who.StartsWith("a-disabled", StringComparison.Ordinal)) await StaffUsage.DisableByOperatorInDbAsync(Root, person.StaffId);
        if (who == "suspended") await SuspendOkAsync(a, person);
        var before = (await SnapshotAsync(tenant), await SnapshotAsync(other));

        var (exit, _) = await StaffOperator.ConfirmedAsync(Root, StaffOperator.Reactivate, tenant,
            who switch { "nobody" => "nobody.at.all", "only-in-another-clinic" => there.User.UserId, _ => person.User.UserId });

        Assert.Equal(1, exit);
        Assert.Equal(before, (await SnapshotAsync(tenant), await SnapshotAsync(other)));
    }

    [Theory]
    [InlineData("suspended")]
    [InlineData("disabled-again")]
    [Trait("Req", "SA-44")]
    [Trait("Req", "SA-42")]
    public async Task SA44_if_somebody_acts_while_the_operator_is_typing_the_person_is_not_brought_back_over_that(string meanwhile)
    {
        // 確かめの画面を読んでいる間に、別の管理者の承認で戻り、すぐ止められた（または、また無効にされた）。見ていない経緯を越えて有効にしない
        var w = await TwoAdminsAsync();
        var nurse = await NurseAsync(w.Tenant);
        await DisableOkAsync(w.A, nurse);
        var request = await RequestUsageAsync(w.A, nurse, StaffUsage.Active);
        var input = new DuringPrompt(async () =>
        {
            await ApproveOkAsync(w.B, request);
            await SuspendOkAsync(w.B, nurse);
            if (meanwhile == "disabled-again") await DisableOkAsync(w.B, nurse);
        }, nurse.User.UserId);

        var (exit, _) = await StaffOperator.RunAsync(Root, input, StaffOperator.Reactivate, w.Tenant.Code, nurse.User.UserId, "--reason", StaffOperator.Reason);

        Assert.True(input.WasAsked, "打ち直しを求めずに進んだ");
        Assert.Equal(1, exit);
        var changes = await ChangesAsync(nurse);
        Assert.Equal(meanwhile == "suspended" ? StaffUsage.Suspended : StaffUsage.Disabled, (await StateAsync(nurse)).Status);
        Assert.Equal((meanwhile == "suspended" ? 4 : 5, "user"), (changes.Count, changes[^1].ActorKind));
    }

    // ---- 変える前の確かめ（SA-42） ----

    [Theory]
    [InlineData(StaffOperator.Disable)]
    [InlineData(StaffOperator.Reactivate)]
    [Trait("Req", "SA-42")]
    public async Task SA42_before_changing_the_operator_sees_who_stopped_the_person_when_and_why_and_a_wrong_retyping_changes_nothing(string command)
    {
        var w = await TwoAdminsAsync();
        var (c, cStaff) = await ThirdAdminAsync(w.Tenant);
        var target = command == StaffOperator.Disable ? w.BStaff : await CreateStaffAsync(w.Tenant, "test-doctor-01", "架空 医師一", Role.Physician);
        const string Why = "端末をなくしたと電話があったため（試験）";
        await StaffUsage.ChangeOkAsync(Root, c, target.StaffId, StaffUsage.Suspended, "前の理由（試験）");
        if (command == StaffOperator.Disable)
        {
            await StaffUsage.ChangeOkAsync(Root, c, target.StaffId, StaffUsage.Active, "間違えたため（試験）");
            await StaffUsage.ChangeOkAsync(Root, c, target.StaffId, StaffUsage.Suspended, Why);
        }
        else await StaffUsage.ChangeOkAsync(Root, c, target.StaffId, StaffUsage.Disabled, Why);

        var day = (string)(await StaffUsage.ScalarAsync(Root,
            "SELECT to_char(changed_at AT TIME ZONE 'UTC', 'YYYY-MM-DD') FROM access.user_usage_change WHERE user_id = @u ORDER BY revision DESC LIMIT 1", ("u", await UserIdOf(target))))!;
        var before = await SnapshotAsync(w.Tenant);

        foreach (var typed in new[] { "\n", "はい\n", "yes\n", w.Tenant.Code + "\n", w.AStaff.User.UserId + "\n", target.User.UserId[..^1] + "\n", "" }) // 最後は、入力が閉じている（端末のない実行）
        {
            var (exit, output) = await StaffOperator.RunAsync(Root, typed, command, w.Tenant.Code, target.User.UserId, "--reason", StaffOperator.Reason);

            Assert.True(exit == 1, $"打ち直しが違うのに {exit} で終わった（{typed.Trim()}）");
            Assert.Equal(before, await SnapshotAsync(w.Tenant));
            foreach (var shown in new[] { target.User.UserId, target.User.DisplayName, cStaff.User.UserId, day, Why }) Assert.Contains(shown, output, StringComparison.Ordinal);
            Assert.DoesNotContain("前の理由（試験）", output, StringComparison.Ordinal); // 最後の変更だけ
            Assert.Matches(command == StaffOperator.Disable ? "admin|管理者" : "physician|医師", output); // 対象の職種
            Assert.Matches(command == StaffOperator.Disable ? "suspended|停止" : "disabled|無効", output); // 今の利用状態
        }

        await StaffOperator.ConfirmedOkAsync(Root, command, target); // 正しく打ち直せば、変わる
        Assert.NotEqual(before, await SnapshotAsync(w.Tenant));
    }

    [Theory]
    [InlineData(StaffOperator.Disable, 0)] // 求めた状態になっている
    [InlineData(StaffOperator.Reactivate, 1)] // 無効でない人は断る
    [Trait("Req", "SA-42")]
    public async Task SA42_running_the_command_a_second_time_adds_no_second_change(string command, int expected)
    {
        var w = await TwoAdminsAsync();
        var nurse = await NurseAsync(w.Tenant);
        if (command == StaffOperator.Reactivate) await DisableOkAsync(w.A, nurse);
        else await SuspendOkAsync(w.A, nurse);
        await StaffOperator.ConfirmedOkAsync(Root, command, nurse);
        var before = await SnapshotAsync(w.Tenant);

        var (exit, output) = await StaffOperator.ConfirmedAsync(Root, command, w.Tenant, nurse.User.UserId);

        Assert.True(exit == expected, $"2回目が {exit} で終わった：{output}");
        Assert.Equal(before, await SnapshotAsync(w.Tenant));
    }

    [Theory]
    [InlineData("an-admin")]
    [InlineData("the-operator")]
    [Trait("Req", "SA-42")]
    public async Task SA42_disabling_a_person_who_is_already_disabled_ends_well_without_asking_and_shows_who_did_it_when_and_why(string by)
    {
        var (tenant, a, admin) = await OneAdminAsync();
        var nurse = await NurseAsync(tenant);
        if (by == "an-admin") await DisableOkAsync(a, nurse);
        else await StaffOperator.ConfirmedOkAsync(Root, StaffOperator.Disable, nurse);
        var last = (await ChangesAsync(nurse))[^1];
        var day = (string)(await StaffUsage.ScalarAsync(Root, "SELECT to_char(changed_at AT TIME ZONE 'UTC', 'YYYY-MM-DD') FROM access.user_usage_change WHERE id = @i", ("i", last.Id)))!;
        var before = await SnapshotAsync(tenant);
        var input = new DuringPrompt(() => Task.CompletedTask, "");

        var (exit, output) = await StaffOperator.RunAsync(Root, input, StaffOperator.Disable, tenant.Code, nurse.User.UserId, "--reason", "別の理由（試験）"); // 前の理由が、渡した理由の写しでなく履歴から出ることを見る

        Assert.True(exit == 0, output);
        Assert.False(input.WasAsked, "何も変えないのに、打ち直しを求めた");
        foreach (var shown in new[] { nurse.User.UserId, nurse.User.DisplayName, day, last.Reason }) Assert.Contains(shown, output, StringComparison.Ordinal);
        Assert.Matches("nurse|看護師", output);
        Assert.Matches(by == "an-admin" ? admin.User.UserId : "operator|運用者", output);
        Assert.Equal(before, await SnapshotAsync(tenant));
    }

    [Theory]
    [InlineData(StaffOperator.Disable)]
    [InlineData(StaffOperator.Reactivate)]
    [InlineData(StaffOperator.AllowSelfApproval)]
    [Trait("Req", "SA-42")]
    public async Task SA42_a_name_or_a_reason_with_control_characters_cannot_forge_or_repaint_the_operators_screen(string command)
    {
        // 氏名と停止の理由は、乗っ取った管理者が決められる。端末にそのまま出すと、行を消す・別の行に見せかけることができる（#1283 のレビューの推奨）
        const string Forged = "FORGEDLINE";
        const string Nasty = "\u001b[2K\u001b[1A\u0007\u0008\u009b1m\u202e\u2066\u2028" + Forged + "\r\n" + Forged;
        var w = await TwoAdminsAsync();
        var target = command == StaffOperator.Disable ? w.BStaff : await CreateStaffAsync(w.Tenant, "test-nasty-01", "架空 職員一", command == StaffOperator.AllowSelfApproval ? [Role.Admin] : [Role.Nurse]);
        Assert.Equal(1, await StaffUsage.ExecAsync(Root, "UPDATE access.user_account SET display_name = @n WHERE id = @u", ("n", "架空" + Nasty), ("u", await UserIdOf(target))));
        await StaffUsage.ChangeOkAsync(Root, w.A, target.StaffId, StaffUsage.Suspended, "理由" + Nasty);
        if (command == StaffOperator.Reactivate) await StaffUsage.ChangeOkAsync(Root, w.A, target.StaffId, StaffUsage.Disabled, "理由" + Nasty);

        var (_, output) = await TenantExportTestBase.RunAsync(Root.Database, "\n",
            command == StaffOperator.AllowSelfApproval ? [command, w.Tenant.Code, "--reason", StaffOperator.Reason] : [command, w.Tenant.Code, target.User.UserId, "--reason", StaffOperator.Reason]);

        Assert.Contains(target.User.UserId, output, StringComparison.Ordinal); // だれの話かは分かる
        Assert.Contains("架空", output, StringComparison.Ordinal);
        Assert.DoesNotContain(output, c => (char.IsControl(c) && c is not ('\n' or '\r')) || c is '\u202e' or '\u2066' or '\u2028');
        Assert.DoesNotContain(output.Split('\n', '\r'), l => l.TrimStart().StartsWith(Forged, StringComparison.Ordinal)); // 改行で、にせの行を作れない
    }
}
