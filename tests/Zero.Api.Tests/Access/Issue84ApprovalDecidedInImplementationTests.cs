using System.Net;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 申請と承認で、実装で決めた振る舞い（#84 の実装B。docs/specs/staff-administration.md 21.2）。受入テストの範囲の外なので、実装者が書いた。
/// </summary>
[Trait("Issue", "84")]
public sealed class Issue84ApprovalDecidedInImplementationTests : Issue84ApprovalTestBase
{
    [Fact]
    [Trait("Req", "SA-19")]
    public async Task The_preview_says_staff_disabled_when_the_target_of_a_role_change_was_disabled_after_the_request()
    {
        var w = await TwoAdminsAsync();
        var nurse = await NurseAsync(w.Tenant);
        var id = await RequestRolesAsync(w.A, nurse, Role.Nurse, Role.Clerk);
        await DisableOkAsync(w.B, nurse);
        var detail = await StaffApproval.DetailAsync(w.B, id);
        Assert.Equal((StaffApproval.Pending, "staff_disabled", false), ((string?)detail["status"], (string?)detail["approveBlockedBy"], (bool)detail["canApprove"]!));
        Assert.True((bool)detail["canReject"]!); // 片付ける道は残る
    }

    [Fact]
    [Trait("Req", "SA-15")]
    public async Task A_request_for_a_permission_setting_that_did_not_come_through_the_api_is_really_applied_when_it_is_approved()
    {
        // 行だけがあっても（取り込みなど）、承認したのに何も変わらない決定を作らない。実装Fまでは承認できない（not_supported）ことで、実装Fからは本当に変わることで守る
        var w = await TwoAdminsAsync();
        var id = Guid.NewGuid();
        await StaffUsage.ExecAsync(Root,
            """
            INSERT INTO access.staff_change_request
                (id, tenant_id, kind, setting_key, base_setting_revision, requested_setting_value, reason, requester_usage_revision, requester_roles_revision, requester_credential_revision, requested_by, requested_at, expires_at)
            VALUES (@id, @t, 'permission_setting', 'staff.patient_registration_roles', 0, '["nurse"]'::jsonb, '試験', 0, 0, 0, @a, now() - interval '30 days', now() + interval '30 days')
            """, ("id", id), ("t", w.Tenant.Id), ("a", await UserIdOf(w.AStaff)));
        var detail = await StaffApproval.DetailAsync(w.B, id);
        Assert.Equal((null, true, true), ((string?)detail["approveBlockedBy"], (bool)detail["canApprove"]!, (bool)detail["canReject"]!));
        await ApproveOkAsync(w.B, id);
        var change = Assert.Single(await SecuritySettings.PermissionChangesAsync(Root, w.Tenant));
        Assert.Equal((id, "[\"nurse\"]", w.AStaff.User.UserId, w.BStaff.User.UserId, "other_admin"), (change.ChangeRequestId, change.New, change.ChangedBy, change.ApprovedBy, change.ApprovalKind));
        var item = await SecuritySettings.ItemAsync(w.A, SecuritySettings.Registration);
        Assert.Equal((1L, "nurse"), ((long)item["revision"]!, string.Join(",", StaffDirectoryApi.Names(item["value"]))));
        Assert.Equal((id, "approved"), (Assert.Single(await DecisionsAsync(w.Tenant)).RequestId, (await DecisionsAsync(w.Tenant))[0].Outcome));
    }

    [Theory]
    [InlineData("/api/admin/staff-changes?status=applied")]
    [InlineData("/api/admin/staff-changes/not-a-change-id")]
    [Trait("Req", "SA-19")]
    public async Task An_unknown_status_or_a_broken_request_id_is_400(string path)
    {
        var w = await TwoAdminsAsync();
        using var response = await w.A.GetAsync(path);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("active", false)]
    [InlineData("inactive", true)]
    [Trait("Req", "SA-11")]
    public async Task A_row_older_than_approvals_can_be_written_by_the_application_role_only_before_the_clinic_is_activated(string status, bool accepted)
    {
        // 取り込みは実行用の役割で書くので、有効にする前の医療機関（だれもログインできない）だけは通す。状態は所有者しか変えられない
        var w = await TwoAdminsAsync();
        var nurse = await NurseAsync(w.Tenant);
        await StaffUsage.ExecAsync(Root, "UPDATE tenancy.tenant SET status = @s WHERE id = @t", ("s", status), ("t", w.Tenant.Id));
        await using var app = new NpgsqlConnection(Root.Database.ConnectionString);
        await app.OpenAsync(Ct);
        await using var transaction = await app.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", app, transaction))
        {
            scope.Parameters.AddWithValue("t", w.Tenant.Id.ToString());
            await scope.ExecuteNonQueryAsync(Ct);
        }

        await using (var activate = new NpgsqlCommand("UPDATE tenancy.tenant SET status = 'inactive' WHERE id = @t", app, transaction))
        {
            activate.Parameters.AddWithValue("t", w.Tenant.Id);
            await transaction.SaveAsync("before", Ct);
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => activate.ExecuteNonQueryAsync(Ct))).SqlState);
            await transaction.RollbackAsync("before", Ct);
        }

        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO access.staff_role_change (tenant_id, staff_id, changed_by, changed_at, roles_before, roles_after, reason, approval_kind)
            VALUES (@t, @s, @a, now(), '{nurse}', '{physician}', '試験', 'before_approval')
            """, app, transaction);
        insert.Parameters.AddWithValue("t", w.Tenant.Id);
        insert.Parameters.AddWithValue("s", nurse.StaffId);
        insert.Parameters.AddWithValue("a", await UserIdOf(w.AStaff));
        if (accepted)
        {
            Assert.Equal(1, await insert.ExecuteNonQueryAsync(Ct));
            return;
        }

        var refused = await Assert.ThrowsAsync<PostgresException>(() => insert.ExecuteNonQueryAsync(Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        Assert.Contains("before_approval", refused.MessageText, StringComparison.Ordinal); // 権限でなく、トリガーが拒んだ
    }

    [Theory]
    [InlineData("UPDATE access.session SET ended_at = now(), end_reason = 'usage_stopped' WHERE user_id = @u AND ended_at IS NULL")]
    [InlineData("UPDATE access.user_account SET usage_status = 'suspended', usage_revision = usage_revision + 1 WHERE id = @u")]
    [Trait("Req", "SA-5")]
    public async Task A_password_change_that_waited_while_its_session_or_account_was_stopped_is_401_and_changes_nothing(string meanwhile)
    {
        // #1257 の申し送り：行のロックを待つ間に止められた人が、パスワードを変えて終わる（止めた後にも使える資格情報を作る）ことがないか
        var w = await TwoAdminsAsync();
        var user = await UserIdOf(w.BStaff);
        await using var holder = await StaffUsage.OpenAdminAsync(Root);
        await using var transaction = await holder.BeginTransactionAsync(Ct);
        async Task<int> ExecAsync(string sql)
        {
#pragma warning disable CA2100 // 呼び出し元は、この試験の定数の SQL だけ
            await using var command = new NpgsqlCommand(sql, holder, transaction);
#pragma warning restore CA2100
            command.Parameters.AddWithValue("u", user);
            return await command.ExecuteNonQueryAsync(Ct);
        }

        await ExecAsync("SELECT 1 FROM access.user_account WHERE id = @u FOR UPDATE");
        var before = await StaffUsage.ScalarAsync(Root, "SELECT password_hash || '|' || credential_revision FROM access.user_account WHERE id = @u", ("u", user));
        var request = w.B.PostAsync(AuthApi.ChangePassword, new { currentPassword = Password, newPassword = "Kakuu-Pass-Atarashii-84" });
        for (var i = 0; i < 300 && !request.IsCompleted; i++)
        {
            if ((bool)(await StaffUsage.ScalarAsync(Root, $"SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE {holder.ProcessID} = ANY (pg_blocking_pids(pid)))"))!) break;
            await Task.Delay(100, Ct);
        }

        Assert.False(request.IsCompleted, "パスワードの変更が、利用者の行のロックを待たずに終わった");
        Assert.Equal(1, await ExecAsync(meanwhile));
        await transaction.CommitAsync(Ct);
        using var response = await request.WaitAsync(TimeSpan.FromSeconds(60), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(before, await StaffUsage.ScalarAsync(Root, "SELECT password_hash || '|' || credential_revision FROM access.user_account WHERE id = @u", ("u", user)));
    }
}
