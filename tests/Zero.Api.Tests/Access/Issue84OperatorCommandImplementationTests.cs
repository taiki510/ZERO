using Npgsql;
using Zero.Api.Tests.FhirApi.Interchange;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 運用者のコマンド（#84 の実装D）のうち、実装で決めたことの試験（docs/specs/staff-administration.md 21.5節の「実装で決めたこと」）。実装者が、受入テストのほかに足した。
/// 標準エラーはプロセスに1つなので、ほかの試験と重ねずに動かす集まりに入れる。
/// </summary>
[Trait("Issue", "84")]
[Collection(nameof(Issue307ConsoleCapture))]
public sealed class Issue84OperatorCommandImplementationTests : Issue84OperatorTestBase
{
    /// <summary>打つ場所を間違えたパスワード（架空）。利用者IDの形にも、医療機関コードの形にも合わない。</summary>
    private const string Misplaced = "Kakuu-Pass-Misplaced2026x";

    private const string Address = "198.51.100.77";

    private async Task<(int Exit, string Output, string Error)> CapturedAsync(TextReader input, params string[] args)
    {
        var error = new StringWriter();
        var original = Console.Error;
        Console.SetError(error);
        try
        {
            var (exit, output) = await StaffOperator.RunAsync(Root, input, args);
            return (exit, output, error.ToString());
        }
        finally
        {
            Console.SetError(original);
        }
    }

    // ---- 鍵の記録が指せる理由の行の種類 ----

    [Theory]
    [InlineData("app")]
    [InlineData("owner")]
    [Trait("Req", "SA-42")]
    [Trait("Req", "SA-25")]
    public async Task SA42_a_key_cannot_be_recorded_as_issued_by_the_operator_on_the_strength_of_an_unlock(string who)
    {
        // ロックを解いた理由の行は、鍵の行に使われないまま残る。それを指せると、アプリの接続を奪った人が、
        // 自分の入れ替えた鍵を「運用者が作った」ように見せられる
        var (tenant, _, admin) = await OneAdminAsync();
        var (exit, _) = await StaffOperator.RunAsync(Root, "", StaffOperator.Unlock, tenant.Code, admin.User.UserId, "--reason", StaffOperator.Reason);
        Assert.Equal(0, exit);
        await StaffOperator.RecoverOkAsync(Root, admin);
        var actions = await StaffOperator.ActionsAsync(Root, tenant);
        var unlocked = Assert.Single(actions, a => a.Kind == "unlocked");
        await using var connection = who == "app" ? await new IsolationDb(Root).OpenAppAsync() : await new IsolationDb(Root).OpenOwnerAsync();

        Assert.Equal((PostgresErrorCodes.ForeignKeyViolation, "fk_second_factor_change_operator_account_action"), await InsertAsync(unlocked.Id));

        // 復旧の理由の行は、復旧と同じトランザクションで鍵の行に使われているので、もう指せない
        Assert.Equal((PostgresErrorCodes.UniqueViolation, "ix_second_factor_change_tenant_id_operator_action_id"), await InsertAsync(Assert.Single(actions, a => a.Kind == "recovered").Id));

        // 種類の列は生成列なので、書く側が決められない
        Assert.Equal("428C9" /* generated_always */, (await InsertAsync(unlocked.Id, ", operator_action_kind", ", 'unlocked'")).State);

        async Task<(string? State, string? Constraint)> InsertAsync(Guid action, string column = "", string value = "")
        {
            await using var transaction = await IsolationDb.BeginForAsync(connection, tenant.Id.ToString());
            try
            {
                await IsolationDb.ExecAsync(connection, $"""
                    INSERT INTO access.second_factor_change (id, tenant_id, user_id, kind, operator_action_id, changed_at{column})
                    VALUES (gen_random_uuid(), '{tenant.Id}', '{unlocked.UserId}', 're_enrolled', '{action}', now(){value});
                    """, transaction);
                return (null, null);
            }
            catch (PostgresException exception)
            {
                return (exception.SqlState, exception.ConstraintName);
            }
        }
    }

    // ---- 断ったときの標準エラー ----

    [Theory]
    [InlineData(StaffOperator.Unlock)]
    [InlineData(StaffOperator.Recover)]
    [InlineData(StaffOperator.Disable)]
    [InlineData(StaffOperator.Reactivate)]
    [Trait("Req", "SA-42")]
    public async Task SA42_what_was_typed_never_appears_in_the_message_of_a_refusal_wherever_it_was_typed(string command)
    {
        var (tenant, _, admin) = await OneAdminAsync();
        var (code, id) = (tenant.Code, admin.User.UserId);
        var before = await SnapshotAsync(tenant);
        string[] reason = ["--reason", StaffOperator.Reason];
        var refused = new Dictionary<string, string[]>
        {
            ["医療機関コードの場所"] = [command, Misplaced, id, .. reason],
            ["利用者IDの場所"] = [command, code, Misplaced, .. reason],
            ["余分な引数"] = [command, code, id, .. reason, Misplaced],
            ["知らない引数の値"] = [command, code, id, .. reason, "--password", Misplaced],
            ["知らない引数の名前"] = [command, code, id, .. reason, "--" + Misplaced, "x"],
            ["長すぎる理由"] = [command, code, id, "--reason", Misplaced + new string('長', 500)],
            ["2つ目の理由"] = [command, code, id, .. reason, "--reason", Misplaced],
            ["接続元の場所"] = [command, code, id, "--trust-source", Misplaced, .. reason],
            ["接続元の範囲"] = [command, code, id, "--trust-source", Address + "/24", .. reason],
            ["止める人の場所"] = [command, code, id, "--suspend", Misplaced, .. reason],
        };
        foreach (var (place, args) in refused)
        {
            var (exit, output, error) = await CapturedAsync(new StringReader(StaffOperator.Temporary + "\n"), args);

            Assert.True(exit == 1, $"{place}：断るはずが {exit}");
            Assert.DoesNotContain("Parameter", error, StringComparison.Ordinal); // 内部の引数の名前を出さない
            Assert.True(error.Contains("何も変えていません", StringComparison.Ordinal) || place is "医療機関コードの場所" or "長すぎる理由", $"{place}：何も変えていないことを言っていない：{error}");
            foreach (var typed in new[] { Misplaced, StaffOperator.ReasonMark, StaffOperator.Temporary, Address })
                Assert.False((error + output).Contains(typed, StringComparison.OrdinalIgnoreCase), $"{place}：打った値が出ている");
        }

        Assert.Equal(before, await SnapshotAsync(tenant));
    }

    [Theory]
    [InlineData(StaffOperator.Unlock)]
    [InlineData(StaffOperator.Recover)]
    [InlineData(StaffOperator.Disable)]
    [InlineData(StaffOperator.Reactivate)]
    [Trait("Req", "SA-42")]
    public async Task SA42_when_the_database_refuses_the_message_has_only_the_code_and_no_row_or_reason(string command)
    {
        var (tenant, a, admin) = await OneAdminAsync();
        var nurse = await NurseAsync(tenant);
        if (command == StaffOperator.Reactivate) await DisableOkAsync(a, nurse);
        var target = command == StaffOperator.Recover ? admin : nurse;
        var name = (string)(await StaffUsage.ScalarAsync(Root, "SELECT display_name FROM access.user_account WHERE id = @u", ("u", await UserIdOf(target))))!;
        await StaffOperator.BreakAuditAsync(Root);
        string[] trust = command == StaffOperator.Unlock ? ["--trust-source", Address] : [];

        var (exit, _, error) = await CapturedAsync(
            new StringReader((command == StaffOperator.Recover ? StaffOperator.Temporary : target.User.UserId) + "\n"),
            [command, tenant.Code, target.User.UserId, .. trust, "--reason", StaffOperator.Reason]);

        Assert.Equal(1, exit);
        Assert.Contains("SQLSTATE P0001", error, StringComparison.Ordinal);
        foreach (var hidden in new[] { "audit is broken", StaffOperator.ReasonMark, StaffOperator.Temporary, Address, target.User.UserId, name, (await UserIdOf(target)).ToString() })
            Assert.DoesNotContain(hidden, error, StringComparison.OrdinalIgnoreCase);
    }

    // ---- 戻せない管理者 ----

    [Theory]
    [InlineData("not_issued", "2人の管理者が分けて渡します")]
    [InlineData("awaiting_reissue", "--reissue-imported-admin を使ってください")]
    [Trait("Req", "SA-40")]
    public async Task SA40_an_admin_who_cannot_be_recovered_is_refused_with_the_way_to_go_before_the_password_is_asked(string credentials, string way)
    {
        // DB の CHECK も止めるが、それだけだと「SQLSTATE」としか出ず、運用者は次にすることが分からない
        var w = await TwoAdminsAsync();
        await StaffUsage.ExecAsync(Root, $"UPDATE access.user_account SET credential_status = '{credentials}', password_hash = NULL, second_factor_secret = NULL, second_factor_enrolled_by = NULL WHERE id = '{await UserIdOf(w.BStaff)}'");
        var input = new DuringPrompt(() => Task.CompletedTask, StaffOperator.Temporary);

        var (exit, _, error) = await CapturedAsync(input, StaffOperator.Recover, w.Tenant.Code, w.BStaff.User.UserId, "--reason", StaffOperator.Reason);

        Assert.Equal(1, exit);
        Assert.False(input.WasAsked, "断ると分かっているのに、パスワードを求めた");
        Assert.Contains(way, error, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SA-40")]
    public async Task SA40_the_names_of_the_people_to_be_stopped_are_shown_before_the_password_is_asked()
    {
        // 利用者IDを1文字違えて別の人を止める誤りに、変える前に気づけるように
        var w = await TwoAdminsAsync();
        var nurse = await NurseAsync(w.Tenant);
        var before = await SnapshotAsync(w.Tenant);

        var (exit, output, _) = await CapturedAsync(new StringReader(""), // パスワードを入れずにやめる
            StaffOperator.Recover, w.Tenant.Code, w.BStaff.User.UserId, "--suspend", w.AStaff.User.UserId, "--suspend", nurse.User.UserId, "--reason", StaffOperator.Reason);

        Assert.Equal(1, exit);
        var shown = output[..output.IndexOf("仮のパスワードを1行で入力", StringComparison.Ordinal)];
        foreach (var person in new[] { w.BStaff, w.AStaff, nurse })
        {
            var name = (string)(await StaffUsage.ScalarAsync(Root, "SELECT display_name FROM access.user_account WHERE id = @u", ("u", await UserIdOf(person))))!;
            Assert.Contains($"- {person.User.UserId}（{name}）", shown, StringComparison.Ordinal);
        }

        Assert.Equal(before, await SnapshotAsync(w.Tenant));
    }

    // ---- 打ち直しの間の変化 ----

    [Theory]
    [InlineData(StaffOperator.Disable)]
    [InlineData(StaffOperator.Reactivate)]
    [Trait("Req", "SA-42")]
    [Trait("Req", "SA-43")]
    [Trait("Req", "SA-44")]
    public async Task SA42_if_the_roles_were_changed_while_the_operator_is_typing_the_person_is_left_as_they_are(string command)
    {
        // 見せたのは看護師。待つ間に管理者の職種が付いた。利用状態は変わっていないので、職種の版まで比べないと気づかない
        var w = await TwoAdminsAsync();
        var nurse = await NurseAsync(w.Tenant);
        if (command == StaffOperator.Reactivate) await DisableOkAsync(w.A, nurse);
        var state = await StateAsync(nurse);
        var afterwards = "";
        var input = new DuringPrompt(async () =>
        {
            await StaffUsage.ExecAsync(Root, $"UPDATE access.staff SET roles = ARRAY['nurse', 'admin'], roles_revision = roles_revision + 1 WHERE id = '{nurse.StaffId}'");
            afterwards = await SnapshotAsync(w.Tenant);
        }, nurse.User.UserId);

        var (exit, _, error) = await CapturedAsync(input, command, w.Tenant.Code, nurse.User.UserId, "--reason", StaffOperator.Reason);

        Assert.True(input.WasAsked, "打ち直しを求めずに進んだ");
        Assert.Equal(1, exit);
        Assert.Contains("確かめている間に", error, StringComparison.Ordinal);
        Assert.Equal(afterwards, await SnapshotAsync(w.Tenant));
        Assert.Equal(state, await StateAsync(nurse));
    }

    // ---- 端末に出す氏名と理由 ----

    [Theory]
    [InlineData(StaffOperator.Disable)]
    [InlineData(StaffOperator.AllowSelfApproval)]
    [Trait("Req", "SA-42")]
    public async Task SA42_names_and_reasons_chosen_by_the_staff_cannot_hide_who_stopped_the_person(string command)
    {
        // 氏名と理由は、乗っ取った管理者が決められる。ESC（表示を消す）・改行（にせの行）・向きを変える文字を入れても、そのまま端末に出さない
        var (tenant, a, admin) = await OneAdminAsync();
        var target = command == StaffOperator.Disable ? await NurseAsync(tenant) : admin;
        if (command == StaffOperator.Disable) await SuspendOkAsync(a, target);
        await StaffUsage.ExecAsync(Root, $"UPDATE access.user_account SET display_name = E'試験\u001b[2J' || chr(8238) || '花子' WHERE id = '{await UserIdOf(target)}'");

        string[] who = command == StaffOperator.Disable ? [target.User.UserId] : [];
        var (exit, output, _) = await CapturedAsync(new StringReader("違う入力\n"), [command, tenant.Code, .. who, "--reason", "確かめた\n- にせの行"]);

        Assert.Equal(1, exit); // 打ち直しが違うので、何も変えずに終わる
        Assert.Contains(@"試験\u{1B}[2J\u{202E}花子", output, StringComparison.Ordinal);
        Assert.Contains(@"確かめた\u{A}- にせの行", output, StringComparison.Ordinal);
        Assert.DoesNotContain(output, c => char.IsControl(c) && c is not ('\n' or '\r'));
        Assert.DoesNotContain('\u202E', output);
    }

    [Theory]
    [InlineData("架空 花子・𠮷野", "架空 花子・𠮷野")]
    [InlineData("a\r\n\tb", @"a\u{D}\u{A}\u{9}b")]
    [InlineData("a\u2028\u2029\u200b\ufeffb", @"a\u{2028}\u{2029}\u{200B}\u{FEFF}b")]
    [InlineData("a\U000E0041b", @"a\u{E0041}b")]
    [Trait("Req", "SA-42")]
    public void SA42_only_visible_characters_reach_the_terminal(string text, string expected) => Assert.Equal(expected, OperatorText.Safe(text));

    [Fact]
    [Trait("Req", "SA-42")]
    public void SA42_an_unpaired_surrogate_does_not_stop_the_command() => Assert.Equal(@"a\u{D800}b", OperatorText.Safe("a" + (char)0xD800 + "b"));
}
