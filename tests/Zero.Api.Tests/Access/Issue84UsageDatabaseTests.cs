using System.Net;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 停止・無効の人の行と履歴が残り、DB が決まりに反する行を拒むこと（#84 の実装A。SA-4・SA-18、NFR-007 の4。
/// docs/specs/staff-administration.md 5.1・5.5）。実装前の受入テスト。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "84")]
public sealed class Issue84UsageDatabaseTests : Issue84UsageTestBase
{
    private const string Usage = "access.user_usage_change";

    [Theory]
    [InlineData(StaffUsage.Suspended)]
    [InlineData(StaffUsage.Disabled)]
    [Trait("Req", "SA-4")]
    [Trait("Req", "NFR-007-4")]
    public async Task SA4_the_rows_the_roles_and_the_login_id_of_a_stopped_member_remain(string status)
    {
        var (tenant, admin, _) = await OneAdminAsync();
        var physician = await CreateStaffAsync(tenant, "test-user-11", "架空 医師一", Role.Physician);
        const string Row = """
            SELECT concat_ws('|', u.id, u.login_id, u.display_name, md5(u.password_hash), md5(u.second_factor_secret), s.id, array_to_string(s.roles, ','))
            FROM access.staff s JOIN access.user_account u ON u.id = s.user_id WHERE s.id = @s
            """;
        var before = (string)(await StaffUsage.ScalarAsync(Root, Row, ("s", physician.StaffId)))!;

        if (status == StaffUsage.Suspended) await SuspendOkAsync(admin, physician);
        else await DisableOkAsync(admin, physician);

        Assert.Equal(before, await StaffUsage.ScalarAsync(Root, Row, ("s", physician.StaffId))); // 資格情報も職種も消さない（4.1）
        Assert.Contains("physician", before, StringComparison.Ordinal);
        // 同じ利用者IDは作り直せない（前の人の記録と混ざらない）
        var again = await Record.ExceptionAsync(() => CreateStaffAsync(tenant, "test-user-11", "架空 別人", Role.Physician));
        Assert.NotNull(again);
        Assert.Equal(1L, await StaffUsage.ScalarAsync(Root, "SELECT count(*) FROM access.user_account WHERE tenant_id = @t AND login_id = 'test-user-11'", ("t", tenant.Id)));
    }

    [Theory]
    [InlineData("user_account", "DELETE")]
    [InlineData("user_account", "TRUNCATE")]
    [InlineData("staff", "DELETE")]
    [InlineData("staff", "TRUNCATE")]
    [InlineData("user_usage_change", "DELETE")]
    [InlineData("user_usage_change", "UPDATE")]
    [InlineData("user_usage_change", "TRUNCATE")]
    [Trait("Req", "SA-4")]
    [Trait("Req", "NFR-007-4")]
    public async Task SA4_the_application_connection_cannot_delete_the_member_or_touch_the_usage_history(string table, string operation)
    {
        var (tenant, admin, _) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        await DisableOkAsync(admin, nurse);
        var sql = (table, operation) switch
        {
            ("user_account", "DELETE") => "DELETE FROM access.user_account WHERE usage_status = 'disabled'",
            ("user_account", _) => "TRUNCATE access.user_account CASCADE",
            ("staff", "DELETE") => "DELETE FROM access.staff",
            ("staff", _) => "TRUNCATE access.staff CASCADE",
            (_, "DELETE") => "DELETE FROM access.user_usage_change",
            (_, "UPDATE") => "UPDATE access.user_usage_change SET reason = '書き換え（試験）'",
            _ => "TRUNCATE access.user_usage_change",
        };

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AppSqlStateAsync(tenant.Id, sql));
        Assert.Equal(false, await StaffUsage.ScalarAsync(Root, "SELECT has_table_privilege('zero_app', 'access.' || @t, @p)", ("t", table), ("p", operation)));
        if (operation == "UPDATE") Assert.Equal(false, await StaffUsage.ScalarAsync(Root, "SELECT has_any_column_privilege('zero_app', 'access.' || @t, 'UPDATE')", ("t", table)));
        Assert.Equal((StaffUsage.Disabled, 2), ((await StateAsync(nurse)).Status, (await ChangesAsync(nurse)).Count));
    }

    [Fact]
    [Trait("Req", "SA-9")]
    public async Task SA9_the_usage_history_is_separated_by_tenant_in_the_database()
    {
        var (tenant, admin, _) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        await SuspendOkAsync(admin, nurse);
        var other = await CreateTenantAsync("kakuu-85", "架空八五医院");

        await using var app = await new IsolationDb(Root).OpenAppAsync();
        await using (var own = await IsolationDb.BeginForAsync(app, tenant.Id.ToString()))
            Assert.Equal(1L, await IsolationDb.ScalarAsync(app, $"SELECT count(*) FROM {Usage}", own));
        await using (var foreign = await IsolationDb.BeginForAsync(app, other.Id.ToString()))
            Assert.Equal(0L, await IsolationDb.ScalarAsync(app, $"SELECT count(*) FROM {Usage}", foreign));
        Assert.Equal(true, await StaffUsage.ScalarAsync(Root, "SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = 'access.user_usage_change'::regclass"));
    }

    // ---- 履歴の行の決まり（5.5 の CHECK）。まず正しい行が通ることを確かめ、1つずつ崩す ----

    /// <param name="request">change_request_id と approved_by を入れるか（none・both・request・approver）。</param>
    [Theory]
    [InlineData("active", "suspended", "user", true, "not_required", "none", true)]
    [InlineData("suspended", "active", "user", true, "not_required", "none", true)]
    [InlineData("suspended", "disabled", "user", true, "not_required", "none", true)]
    [InlineData("active", "disabled", "operator", false, "operator", "none", true)] // 運用者のコマンド（12節）
    [InlineData("disabled", "active", "operator", false, "operator", "none", true)]
    [InlineData("active", "disabled", "user", true, "not_required", "none", false)] // SA-18：1人で、停止を経ずに無効にした行
    [InlineData("disabled", "active", "user", true, "not_required", "none", false)] // 1人で無効から戻した行
    [InlineData("disabled", "suspended", "user", true, "not_required", "none", false)] // 作らない移り変わり
    [InlineData("disabled", "suspended", "operator", false, "operator", "none", false)]
    [InlineData("active", "active", "user", true, "not_required", "none", false)]
    [InlineData("suspended", "suspended", "user", true, "not_required", "none", false)]
    [InlineData("active", "retired", "user", true, "not_required", "none", false)]
    [InlineData("active", "suspended", "user", false, "not_required", "none", false)] // だれがしたか分からない行
    [InlineData("active", "suspended", "operator", true, "operator", "none", false)]
    [InlineData("active", "suspended", "operator", false, "not_required", "none", false)]
    [InlineData("active", "suspended", "user", true, "operator", "none", false)]
    [InlineData("active", "disabled", "user", true, "other_admin", "none", false)] // 承認者のない「別の管理者の承認」
    [InlineData("active", "disabled", "user", true, "self", "none", false)]
    [InlineData("active", "suspended", "user", true, "not_required", "both", false)]
    [Trait("Req", "SA-18")]
    public async Task SA18_the_database_accepts_only_the_transitions_actors_and_approvals_of_the_design(string before, string after, string actorKind, bool withActor, string approvalKind, string request, bool accepted)
    {
        var (tenant, _, adminStaff) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        var actor = await StaffUsage.UserIdAsync(Root, adminStaff.StaffId);

        var state = await InsertStateAsync(tenant.Id, nurse, before, after, actorKind, withActor ? actor : null, approvalKind, request == "both" ? (Guid.NewGuid(), actor) : null, "試験", 1);

        Assert.Equal(accepted ? null : PostgresErrorCodes.CheckViolation, state);
    }

    [Theory]
    [InlineData("", "23514")]
    [InlineData("   ", "23514")]
    [InlineData(null, "23502")]
    [Trait("Req", "SA-5")]
    public async Task SA5_the_database_requires_a_reason(string? reason, string sqlState)
    {
        var (tenant, _, adminStaff) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        var actor = await StaffUsage.UserIdAsync(Root, adminStaff.StaffId);
        Assert.Null(await InsertStateAsync(tenant.Id, nurse, "active", "suspended", "user", actor, "not_required", null, new string('あ', 500), 1)); // 対照
        Assert.Equal(sqlState, await InsertStateAsync(tenant.Id, nurse, "active", "suspended", "user", actor, "not_required", null, reason, 1));
        Assert.Equal("23514", await InsertStateAsync(tenant.Id, nurse, "active", "suspended", "user", actor, "not_required", null, new string('あ', 501), 1));
    }

    [Fact]
    [Trait("Req", "SA-5")]
    public async Task SA5_the_database_rejects_the_same_revision_twice_an_unknown_status_and_negative_revisions()
    {
        var (tenant, admin, adminStaff) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        await SuspendOkAsync(admin, nurse); // 版1の行がある
        var actor = await StaffUsage.UserIdAsync(Root, adminStaff.StaffId);

        Assert.Equal(PostgresErrorCodes.UniqueViolation, await InsertStateAsync(tenant.Id, nurse, "suspended", "active", "user", actor, "not_required", null, "試験", 1));
        Assert.Null(await InsertStateAsync(tenant.Id, nurse, "suspended", "active", "user", actor, "not_required", null, "試験", 2)); // 対照

        Assert.Equal(PostgresErrorCodes.CheckViolation, await AdminSqlStateAsync("UPDATE access.user_account SET usage_status = 'retired' WHERE tenant_id = @t", tenant.Id));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await AdminSqlStateAsync("UPDATE access.user_account SET usage_revision = -1 WHERE tenant_id = @t", tenant.Id));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await AdminSqlStateAsync("UPDATE access.user_account SET credential_revision = -1 WHERE tenant_id = @t", tenant.Id));
        Assert.Equal(PostgresErrorCodes.NotNullViolation, await AdminSqlStateAsync("UPDATE access.user_account SET usage_status = NULL WHERE tenant_id = @t", tenant.Id));
    }

    [Fact]
    [Trait("Req", "SA-9")]
    public async Task SA9_the_database_rejects_a_history_row_whose_target_or_actor_belongs_to_another_tenant()
    {
        var (tenant, _, adminStaff) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        var other = await CreateTenantAsync("kakuu-85", "架空八五医院");
        var outsider = await CreateStaffAsync(other, "test-nurse-01", "架空 看護外", Role.Nurse);
        var actor = await StaffUsage.UserIdAsync(Root, adminStaff.StaffId);
        var foreignActor = await StaffUsage.UserIdAsync(Root, outsider.StaffId);

        Assert.Null(await InsertStateAsync(tenant.Id, nurse, "active", "suspended", "user", actor, "not_required", null, "試験", 1)); // 対照
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await InsertStateAsync(tenant.Id, outsider, "active", "suspended", "user", actor, "not_required", null, "試験", 1));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await InsertStateAsync(tenant.Id, nurse, "active", "suspended", "user", foreignActor, "not_required", null, "試験", 1));
    }

    /// <summary>履歴の行を入れてみて、拒まれた理由（SQLSTATE）を返す。通ったら null。どちらでも取り消す。</summary>
    private async Task<string?> InsertStateAsync(Guid tenant, TestStaff target, string before, string after, string actorKind, Guid? actor, string approvalKind, (Guid Request, Guid Approver)? approval, string? reason, int revision)
    {
        var user = await StaffUsage.UserIdAsync(Root, target.StaffId);
        await using var connection = await StaffUsage.OpenAdminAsync(Root);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO access.user_usage_change (id, tenant_id, user_id, revision, status_before, status_after, actor_kind, changed_by, approval_kind, change_request_id, approved_by, reason, changed_at)
            VALUES (gen_random_uuid(), @t, @u, @rev, @b, @a, @k, @by, @ap, @req, @apby, @r, now())
            """, connection, transaction);
        command.Parameters.AddWithValue("t", tenant);
        command.Parameters.AddWithValue("u", user);
        command.Parameters.AddWithValue("rev", revision);
        command.Parameters.AddWithValue("b", before);
        command.Parameters.AddWithValue("a", after);
        command.Parameters.AddWithValue("k", actorKind);
        command.Parameters.Add(Nullable("by", NpgsqlTypes.NpgsqlDbType.Uuid, actor));
        command.Parameters.AddWithValue("ap", approvalKind);
        command.Parameters.Add(Nullable("req", NpgsqlTypes.NpgsqlDbType.Uuid, approval?.Request));
        command.Parameters.Add(Nullable("apby", NpgsqlTypes.NpgsqlDbType.Uuid, approval?.Approver));
        command.Parameters.Add(Nullable("r", NpgsqlTypes.NpgsqlDbType.Text, reason));
        try
        {
            await command.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException exception)
        {
            return exception.SqlState;
        }
    }

    private static NpgsqlParameter Nullable(string name, NpgsqlTypes.NpgsqlDbType type, object? value) => new(name, type) { Value = value ?? DBNull.Value };

    private async Task<string?> AdminSqlStateAsync(string sql, Guid tenant)
    {
        await using var connection = await StaffUsage.OpenAdminAsync(Root);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        try
        {
            await IsolationDb.ExecAsync(connection, sql, transaction, ("t", tenant));
            return null;
        }
        catch (PostgresException exception)
        {
            return exception.SqlState;
        }
    }

    private async Task<string?> AppSqlStateAsync(Guid tenant, string sql)
    {
        await using var app = await new IsolationDb(Root).OpenAppAsync();
        await using var transaction = await IsolationDb.BeginForAsync(app, tenant.ToString());
        try
        {
            await IsolationDb.ExecAsync(app, sql, transaction);
            return null;
        }
        catch (PostgresException exception)
        {
            return exception.SqlState;
        }
    }
}
