using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;
using Zero.Modules.Access;
using Zero.Modules.Platform;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 承認者のない権限の設定の変更を、DB が拒むこと（#84 の実装F。docs/specs/staff-administration.md 5.9、SA-11・SA-62、NFR-009 の2）。実装前の受入テスト。
/// どれも、まず正しい行が通ることを対照にして1つずつ崩し、拒まれた理由（SQLSTATE）まで見る。書いた行はすべて取り消す。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
[Trait("Req", "SA-11")]
[Trait("Req", "SA-62")]
[Trait("Req", "NFR-009-2")]
public sealed class Issue84PermissionSettingDatabaseTests : Issue84SecuritySettingsTestBase
{
    private const string Check = PostgresErrorCodes.CheckViolation;
    private const string ForeignKey = PostgresErrorCodes.ForeignKeyViolation;
    private const string Table = "access.permission_setting_change";

    private sealed record People(TestTenant Tenant, Guid A, Guid B, Guid C);

    private async Task<People> PeopleAsync()
    {
        var w = await TwoAdminsAsync();
        var c = await CreateStaffAsync(w.Tenant, "test-admin-03", "架空 管理三", Role.Admin);
        return new People(w.Tenant, await UserIdOf(w.AStaff), await UserIdOf(w.BStaff), await UserIdOf(c));
    }

    private static string Q(Guid? id) => id is null ? "NULL" : $"'{id}'";

    /// <summary>A の申請。</summary>
    private static string Request(People p, Guid id) =>
        $"""
        INSERT INTO access.staff_change_request (id, tenant_id, kind, setting_key, base_setting_revision, requested_setting_value, reason,
            requester_usage_revision, requester_roles_revision, requester_credential_revision, requested_by, requested_at, expires_at)
        VALUES ('{id}', '{p.Tenant.Id}', 'permission_setting', '{SecuritySettings.Registration}', 0, '["nurse"]'::jsonb, '試験', 0, 0, 0, '{p.A}', now(), now() + interval '7 days')
        """;

    private static string Decision(People p, Guid id, string outcome, Guid by, string? kind) =>
        $"""
        INSERT INTO access.staff_change_decision (tenant_id, change_request_id, outcome, requested_by, decided_by, decided_at, approval_kind, reason)
        VALUES ('{p.Tenant.Id}', '{id}', '{outcome}', '{p.A}', '{by}', now(), {(kind is null ? "NULL" : $"'{kind}'")}, {(outcome == "rejected" ? "'試験'" : "NULL")})
        """;

    private static string Applied(People p, Guid? id, Guid? approver, string? kind, Guid? changedBy = null, int revision = 1) =>
        $"""
        INSERT INTO {Table} (tenant_id, key, old_value, new_value, reason, revision, changed_by, changed_at, change_request_id, approved_by, approval_kind)
        VALUES ('{p.Tenant.Id}', '{SecuritySettings.Registration}', NULL, '["nurse"]'::jsonb, '試験', {revision}, '{changedBy ?? p.A}', now(), {Q(id)}, {Q(approver)}, {(kind is null ? "NULL" : $"'{kind}'")})
        """;

    /// <summary>行を順に入れ、最後の行が拒まれた理由を返す（通ったら null）。どちらでも取り消す。途中で拒まれたら準備の誤りとして落とす。</summary>
    private async Task ExpectAsync(string? sqlState, string because, params string[] statements)
    {
        await using var connection = await StaffUsage.OpenAdminAsync(Root);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        foreach (var sql in statements[..^1]) await IsolationDb.ExecAsync(connection, sql, transaction);
        string? actual = null;
        try
        {
            await IsolationDb.ExecAsync(connection, statements[^1], transaction);
            await IsolationDb.ExecAsync(connection, "SET CONSTRAINTS ALL IMMEDIATE", transaction);
        }
        catch (PostgresException exception)
        {
            actual = exception.SqlState;
        }

        Assert.True(sqlState == actual, $"{because}：{sqlState ?? "通る"} のはずが {actual ?? "通った"}");
    }

    [Fact]
    public async Task SA11_SA62_the_database_refuses_a_permission_change_that_no_admin_really_approved()
    {
        var p = await PeopleAsync();
        var id = Guid.NewGuid();
        var (request, byOther, bySelf) = (Request(p, id), Decision(p, id, "approved", p.B, "other_admin"), Decision(p, id, "approved", p.A, "self"));
        await ExpectAsync(null, "別の管理者の承認", request, byOther, Applied(p, id, p.B, "other_admin"));
        await ExpectAsync(null, "自分の承認（兼務）", request, bySelf, Applied(p, id, p.A, "self"));

        await ExpectAsync(ForeignKey, "決定のない申請", request, Applied(p, id, p.B, "other_admin"));
        await ExpectAsync(ForeignKey, "却下された申請", request, Decision(p, id, "rejected", p.B, null), Applied(p, id, p.B, "other_admin"));
        await ExpectAsync(ForeignKey, "決めた人と違う承認者", request, byOther, Applied(p, id, p.C, "other_admin"));
        await ExpectAsync(ForeignKey, "申請した人と違う申請者", request, byOther, Applied(p, id, p.B, "other_admin", changedBy: p.C));
        await ExpectAsync(ForeignKey, "ない申請", request, byOther, Applied(p, Guid.NewGuid(), p.B, "other_admin"));
        await ExpectAsync(ForeignKey, "別の管理者の承認を「自分」と書く", request, byOther, Applied(p, id, p.A, "self"));
        await ExpectAsync(ForeignKey, "自分の承認を「別の管理者」と書く", request, bySelf, Applied(p, id, p.B, "other_admin"));

        await ExpectAsync(Check, "承認者がない", request, byOther, Applied(p, id, null, "other_admin"));
        await ExpectAsync(Check, "申請がない", request, byOther, Applied(p, null, p.B, "other_admin"));
        await ExpectAsync(Check, "どちらもない", Applied(p, null, null, "other_admin"));
        await ExpectAsync(Check, "申請者が「別の管理者」", request, byOther, Applied(p, id, p.A, "other_admin"));
        await ExpectAsync(Check, "別の人が「自分」", request, bySelf, Applied(p, id, p.B, "self"));
        await ExpectAsync(Check, "知らない承認の種類", request, byOther, Applied(p, id, p.B, "operator"));
        await ExpectAsync(PostgresErrorCodes.NotNullViolation, "承認の種類がない", request, byOther, Applied(p, id, p.B, null));
        await ExpectAsync(PostgresErrorCodes.UniqueViolation, "同じ申請の2回目の適用", request, byOther, Applied(p, id, p.B, "other_admin"), Applied(p, id, p.B, "other_admin", revision: 2));
    }

    [Fact]
    public async Task SA11_SA62_the_application_cannot_write_a_permission_change_that_claims_to_be_older_than_approvals()
    {
        var p = await PeopleAsync();
        var old = Applied(p, null, null, "before_approval");
        await using (var app = await new IsolationDb(Root).OpenAppAsync())
        {
            await using (var good = await IsolationDb.BeginForAsync(app, p.Tenant.Id.ToString()))
            {
                var id = Guid.NewGuid();
                foreach (var sql in new[] { Request(p, id), Decision(p, id, "approved", p.B, "other_admin"), Applied(p, id, p.B, "other_admin") }) Assert.Equal(1, await IsolationDb.ExecAsync(app, sql, good)); // 対照
            }

            await using (var transaction = await IsolationDb.BeginForAsync(app, p.Tenant.Id.ToString()))
                await Assert.ThrowsAsync<PostgresException>(() => IsolationDb.ExecAsync(app, old, transaction));
            foreach (var sql in new[] { $"DELETE FROM {Table}", $"UPDATE {Table} SET approval_kind = approval_kind" })
            {
                await using var transaction = await IsolationDb.BeginForAsync(app, p.Tenant.Id.ToString());
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => IsolationDb.ExecAsync(app, sql, transaction))).SqlState);
            }
        }

        await ExpectAsync(Check, "承認者を持つ「この仕組みより前の行」", Applied(p, null, p.B, "before_approval"));
        Assert.Null(await StaffUsage.ScalarAsync(Root,
            "SELECT column_default FROM information_schema.columns WHERE table_schema = 'access' AND table_name = 'permission_setting_change' AND column_name = 'approval_kind'") as string); // 既定値で埋まらない
    }
}

/// <summary>
/// 実装Fの移行を、権限の設定の変更の記録が入った DB に当てる（docs/specs/staff-administration.md 5.9）。実装前の受入テスト。
/// 行のない DB では、行単位のセキュリティの下で1行も直さない誤りや、止めたトリガーを戻し忘れる誤りに気づけない。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
[Trait("Req", "SA-62")]
[Trait("Req", "SA-11")]
public sealed class Issue84PermissionSettingMigrationTests
{
    /// <summary>実装Fの直前の版。</summary>
    private const string Before = "20261228094358_UserNoticeAcks";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SA62_the_migration_marks_the_old_changes_of_every_clinic_keeps_their_contents_and_leaves_every_guard_on()
    {
        await using var database = new TestDatabase();
        await database.CreateAsync();
        var owner = database.OwnerConnectionString;
        await PlatformModule.MigrateAsync(owner, Ct);
        await TenancyModule.MigrateAsync(owner, Ct);
        var options = new DbContextOptionsBuilder<AccessDbContext>();
        AccessDbContext.Configure(options, owner);
        await using (var db = new AccessDbContext(options.Options)) await db.GetService<IMigrator>().MigrateAsync(Before, cancellationToken: Ct);

        foreach (var code in new[] { "kakuu-01", "kakuu-02" })
        {
            var tenant = (await TenancyModule.CreateTenantAsync(owner, TenantCode.Parse(code), "架空クリニック", Ct)).Value;
            await using var connection = new NpgsqlConnection(owner);
            await connection.OpenAsync(Ct);
            await using var transaction = await IsolationDb.BeginForAsync(connection, tenant.ToString());
            await IsolationDb.ExecAsync(connection,
                """
                INSERT INTO access.user_account (id, tenant_id, login_id, display_name, password_hash, must_change_password, unfamiliar_failure_count, created_at)
                VALUES (gen_random_uuid(), @t, 'test-admin-01', '架空 管理一', 'x', false, 0, now());
                INSERT INTO access.staff (id, tenant_id, user_id, roles, created_at) SELECT gen_random_uuid(), @t, id, ARRAY['admin'], now() FROM access.user_account;
                INSERT INTO access.permission_setting_change (tenant_id, key, old_value, new_value, reason, revision, changed_by, changed_at)
                SELECT @t, 'staff.patient_registration_roles', CASE n WHEN 1 THEN NULL ELSE '["nurse"]'::jsonb END, CASE n WHEN 1 THEN '["nurse"]'::jsonb ELSE '[]'::jsonb END, '試験' || n, n, u.id, now() - make_interval(days => 3 - n)
                FROM generate_series(1, 2) n, access.user_account u ORDER BY n;
                """, transaction, ("t", tenant));
            await transaction.CommitAsync(Ct);
        }

        await using var check = new NpgsqlConnection(database.AdminConnectionString);
        await check.OpenAsync(Ct);
        const string Old = "SELECT string_agg(concat_ws('|', id, tenant_id, key, old_value::text, new_value::text, reason, revision, changed_by, changed_at), E'\\n' ORDER BY id) FROM access.permission_setting_change";
        var before = await IsolationDb.ScalarAsync(check, Old);

        await AccessModule.MigrateAsync(owner, Ct);

        Assert.Equal(before, await IsolationDb.ScalarAsync(check, Old));
        Assert.Equal(4L, await IsolationDb.ScalarAsync(check, "SELECT count(*) FROM access.permission_setting_change WHERE approval_kind = 'before_approval' AND change_request_id IS NULL AND approved_by IS NULL"));
        Assert.Equal(true, await IsolationDb.ScalarAsync(check, """
            SELECT bool_and(relrowsecurity AND relforcerowsecurity) FROM pg_class
            WHERE oid IN ('access.permission_setting_change'::regclass, 'access.auth_setting'::regclass, 'access.auth_setting_change'::regclass, 'access.security_review'::regclass)
            """));
        Assert.Equal(0L, await IsolationDb.ScalarAsync(check, """
            SELECT count(*) FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'access' AND t.tgenabled NOT IN ('O', 'A')
            """)); // 移行の途中で止めたトリガーが、止まったまま残らない

        // この表は、もともと権限（SELECT・INSERT だけ）で守っていて、書き換えを拒むトリガーはない。実装Fで足すのは、before_approval の新しい行を拒むもの。
        // それがアプリの行を実際に拒むことは、上の SA11_SA62_the_application_cannot_write_… で見る
        Assert.True((long)(await IsolationDb.ScalarAsync(check, "SELECT count(*) FROM pg_trigger WHERE tgrelid = 'access.permission_setting_change'::regclass AND NOT tgisinternal"))! > 0, "before_approval の新しい行を拒むトリガーがない");
        Assert.Equal(false, await IsolationDb.ScalarAsync(check, "SELECT has_any_column_privilege('zero_app', 'access.permission_setting_change', 'UPDATE') OR has_table_privilege('zero_app', 'access.permission_setting_change', 'DELETE, TRUNCATE, TRIGGER')"));
    }
}
