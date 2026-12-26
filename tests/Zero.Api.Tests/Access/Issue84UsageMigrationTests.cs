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
/// #84 の移行（20261226073115_StaffUsageStatus）を、利用者とログインの記録が入った DB に当てる（docs/specs/staff-administration.md 5.1）。
/// 行のない DB では、FORCE ROW LEVEL SECURITY の下で最後のログインを1行も埋めない誤りに気づけない（#540 と同じ形）。
/// スキーマを途中の版で止めて行を入れるので、この試験だけの使い捨ての DB を使う。架空のデータだけを使う。
/// </summary>
public sealed class Issue84UsageMigrationTests
{
    private const string BeforeUsage = "20261217163618_FacilityProfileVersions";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Issue", "84")]
    [Trait("Req", "SA-70")]
    public async Task The_migration_makes_every_existing_user_active_fills_the_last_login_of_each_tenant_and_keeps_row_security_forced()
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
            await db.GetService<IMigrator>().MigrateAsync(BeforeUsage, cancellationToken: Ct);
        }

        var first = await TenancyModule.CreateTenantAsync(owner, TenantCode.Parse("kakuu-01"), "架空第一クリニック", Ct);
        var second = await TenancyModule.CreateTenantAsync(owner, TenantCode.Parse("kakuu-02"), "架空第二クリニック", Ct);
        var (often, never, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await InsertAsync(owner, first.Value, """
            INSERT INTO access.user_account (id, tenant_id, login_id, display_name, password_hash, must_change_password, unfamiliar_failure_count, created_at)
            VALUES (@often, @t, 'test-user-01', '試験 太郎', 'x', false, 0, now()), (@never, @t, 'test-user-02', '試験 花子', 'x', false, 0, now());
            INSERT INTO access.auth_event (id, tenant_id, occurred_at, action, subject_user_id)
            VALUES (gen_random_uuid(), @t, '2026-12-01T00:00:00Z', 'login.succeeded', @often),
                   (gen_random_uuid(), @t, '2026-12-20T01:02:03Z', 'login.succeeded', @often),
                   (gen_random_uuid(), @t, '2026-12-21T00:00:00Z', 'login.failed', @often),
                   (gen_random_uuid(), @t, '2026-12-21T00:00:00Z', 'login.failed', @never);
            """, ("often", often), ("never", never));
        await InsertAsync(owner, second.Value, """
            INSERT INTO access.user_account (id, tenant_id, login_id, display_name, password_hash, must_change_password, unfamiliar_failure_count, created_at)
            VALUES (@other, @t, 'test-user-01', '試験 次郎', 'x', false, 0, now());
            INSERT INTO access.auth_event (id, tenant_id, occurred_at, action, subject_user_id)
            VALUES (gen_random_uuid(), @t, '2026-12-05T00:00:00Z', 'login.succeeded', @other);
            """, ("other", other));

        await AccessModule.MigrateAsync(owner, Ct);

        await using var check = new NpgsqlConnection(database.AdminConnectionString);
        await check.OpenAsync(Ct);
        async Task<DateTime?> LastLoginAsync(Guid user) => await IsolationDb.ScalarAsync(check, "SELECT last_login_at FROM access.user_account WHERE id = @u", null, ("u", user)) as DateTime?;
        Assert.Equal(new DateTime(2026, 12, 20, 1, 2, 3, DateTimeKind.Utc), await LastLoginAsync(often)); // 失敗でなく、最後の成功
        Assert.Null(await LastLoginAsync(never));
        Assert.Equal(new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc), await LastLoginAsync(other));
        Assert.Equal(3L, await IsolationDb.ScalarAsync(check, "SELECT count(*) FROM access.user_account WHERE usage_status = 'active' AND usage_revision = 0 AND credential_revision = 0"));
        Assert.Equal(0L, await IsolationDb.ScalarAsync(check, "SELECT count(*) FROM access.user_usage_change"));

        // 移行が FORCE を外したまま残さない（行単位のセキュリティは所有者にも効く。ADR-0015）
        Assert.Equal(true, await IsolationDb.ScalarAsync(check,
            "SELECT bool_and(relrowsecurity AND relforcerowsecurity) FROM pg_class WHERE oid IN ('access.user_account'::regclass, 'access.auth_event'::regclass, 'access.user_usage_change'::regclass)"));
    }

    private static async Task InsertAsync(string owner, Guid tenant, string sql, params (string Name, Guid Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await IsolationDb.BeginForAsync(connection, tenant.ToString());
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("t", tenant);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);
    }
}
