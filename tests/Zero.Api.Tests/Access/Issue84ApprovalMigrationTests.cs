using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Zero.Api.Tests.TenantIsolation;
using Zero.Modules.Access;
using Zero.Modules.Platform;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 申請と承認の移行を、職種の変更の記録が入った DB に当てる（#84 の実装B。docs/specs/staff-administration.md 5.2・5.4、SA-11）。実装前の受入テスト。
/// 行のない DB では、行単位のセキュリティの下で1行も直さない誤りや、止めたトリガーを戻し忘れる誤りに気づけない。
/// スキーマを途中の版（実装Aの最後の移行）で止めて行を入れるので、この試験だけの使い捨ての DB を使う。架空のデータだけを使う。
/// </summary>
public sealed class Issue84ApprovalMigrationTests
{
    /// <summary>実装Bの直前の版。</summary>
    private const string BeforeApproval = "20261226073115_StaffUsageStatus";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Issue", "84")]
    [Trait("Status", "Pending")]
    [Trait("Req", "SA-11")]
    public async Task SA11_the_migration_marks_old_role_changes_counts_them_and_leaves_every_guard_on()
    {
        await using var database = new TestDatabase();
        await database.CreateAsync();
        var owner = database.OwnerConnectionString;
        await PlatformModule.MigrateAsync(owner, Ct);
        await TenancyModule.MigrateAsync(owner, Ct);
        var options = new DbContextOptionsBuilder<AccessDbContext>();
        AccessDbContext.Configure(options, owner);
        await using (var db = new AccessDbContext(options.Options))
        {
            await db.GetService<IMigrator>().MigrateAsync(BeforeApproval, cancellationToken: Ct);
        }

        var tenants = new[]
        {
            (await TenancyModule.CreateTenantAsync(owner, TenantCode.Parse("kakuu-01"), "架空第一クリニック", Ct)).Value,
            (await TenancyModule.CreateTenantAsync(owner, TenantCode.Parse("kakuu-02"), "架空第二クリニック", Ct)).Value,
        };
        foreach (var tenant in tenants)
        {
            await using var connection = new NpgsqlConnection(owner);
            await connection.OpenAsync(Ct);
            await using var transaction = await IsolationDb.BeginForAsync(connection, tenant.ToString());
            await IsolationDb.ExecAsync(connection, """
                INSERT INTO access.user_account (id, tenant_id, login_id, display_name, password_hash, must_change_password, unfamiliar_failure_count, created_at)
                SELECT gen_random_uuid(), @t, 'test-user-0' || n, '試験 職員' || n, 'x', false, 0, now() FROM generate_series(1, 3) n;
                INSERT INTO access.staff (id, tenant_id, user_id, roles, created_at)
                SELECT gen_random_uuid(), @t, id, CASE WHEN login_id = 'test-user-01' THEN ARRAY['admin'] ELSE ARRAY['nurse'] END, now() FROM access.user_account;
                INSERT INTO access.staff_role_change (tenant_id, staff_id, changed_by, changed_at, roles_before, roles_after, reason)
                SELECT @t, s.id, a.id, now() - make_interval(days => 3 - n), CASE n WHEN 1 THEN ARRAY['nurse'] ELSE ARRAY['clerk'] END, CASE n WHEN 1 THEN ARRAY['clerk'] ELSE ARRAY['nurse'] END, '配置換え（試験）' || n
                FROM generate_series(1, 2) n, access.staff s JOIN access.user_account u ON u.id = s.user_id, access.user_account a
                WHERE u.login_id = 'test-user-02' AND a.login_id = 'test-user-01' ORDER BY n;
                """, transaction, ("t", tenant));
            await transaction.CommitAsync(Ct);
        }

        await using var check = new NpgsqlConnection(database.AdminConnectionString);
        await check.OpenAsync(Ct);
        const string Old = "SELECT string_agg(concat_ws('|', id, tenant_id, staff_id, changed_by, changed_at, roles_before::text, roles_after::text, reason), E'\\n' ORDER BY id) FROM access.staff_role_change";
        var before = await IsolationDb.ScalarAsync(check, Old);

        await AccessModule.MigrateAsync(owner, Ct);

        Assert.Equal(before, await IsolationDb.ScalarAsync(check, Old)); // 今ある記録の中身は変わらない
        Assert.Equal(4L, await IsolationDb.ScalarAsync(check, "SELECT count(*) FROM access.staff_role_change WHERE approval_kind = 'before_approval' AND change_request_id IS NULL AND approved_by IS NULL"));
        Assert.Equal("0,0,0,0,2,2", await IsolationDb.ScalarAsync(check, "SELECT string_agg(roles_revision::text, ',' ORDER BY roles_revision) FROM access.staff"));
        Assert.Equal(2L, await IsolationDb.ScalarAsync(check, "SELECT count(*) FROM access.staff s JOIN access.user_account u ON u.id = s.user_id WHERE u.login_id = 'test-user-02' AND s.roles_revision = 2"));
        Assert.Equal(0L, await IsolationDb.ScalarAsync(check, "SELECT (SELECT count(*) FROM access.staff_change_request) + (SELECT count(*) FROM access.staff_change_decision) + (SELECT count(*) FROM access.approval_policy)"));

        Assert.Equal(true, await IsolationDb.ScalarAsync(check, """
            SELECT bool_and(relrowsecurity AND relforcerowsecurity) FROM pg_class WHERE oid IN ('access.staff'::regclass, 'access.staff_role_change'::regclass, 'access.staff_change_request'::regclass,
                'access.staff_change_decision'::regclass, 'access.approval_policy'::regclass, 'access.approval_policy_change'::regclass)
            """));
        Assert.Equal(0L, await IsolationDb.ScalarAsync(check, """
            SELECT count(*) FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'access' AND t.tgenabled NOT IN ('O', 'A')
            """)); // 移行の途中で止めたトリガーが、止まったまま残らない

        Assert.True((long)(await IsolationDb.ScalarAsync(check, "SELECT count(*) FROM pg_trigger WHERE tgrelid = 'access.staff_role_change'::regclass AND NOT tgisinternal"))! > 0, "職種の変更の記録に、before_approval の新しい行を拒むトリガーがない");
        // トリガーが実際にアプリの行を拒むことは、Issue84ApprovalDatabaseTests の SA11_the_application_cannot_write_a_row_that_claims_to_be_older_than_approvals で見る
    }
}
