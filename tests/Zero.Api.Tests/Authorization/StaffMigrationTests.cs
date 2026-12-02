using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Zero.Modules.Access;
using Zero.Modules.Platform;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.Authorization;

/// <summary>
/// #85 の移行が、すでにある利用者を職員に移し、仮の印 is_admin を職種「管理者」に置き換えることを確かめる。
/// スキーマを途中の版で止めて行を入れるので、この試験だけの使い捨てのDBを使う（docs/process/lessons.md、PR #14）。
/// </summary>
public sealed class StaffMigrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "REQ-701-4")]
    public async Task REQ701_4_the_migration_gives_every_existing_user_a_staff_record_and_turns_is_admin_into_the_admin_role()
    {
        await using var database = new TestDatabase();
        await database.CreateAsync();
        await PlatformModule.MigrateAsync(database.OwnerConnectionString, Ct);
        await TenancyModule.MigrateAsync(database.OwnerConnectionString, Ct);
        var options = new DbContextOptionsBuilder<AccessDbContext>();
        AccessDbContext.Configure(options, database.OwnerConnectionString);
        await using (var db = new AccessDbContext(options.Options))
        {
            await db.GetService<IMigrator>().MigrateAsync("20261201214709_InitialAccess", cancellationToken: Ct);
        }

        var tenant = await TenancyModule.CreateTenantAsync(database.OwnerConnectionString, TenantCode.Parse("kakuu-01"), "架空第一クリニック", Ct);
        await using (var connection = new NpgsqlConnection(database.OwnerConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var transaction = await TenantIsolation.IsolationDb.BeginForAsync(connection, tenant.Value.ToString());
            await using var insert = new NpgsqlCommand("""
                INSERT INTO access.user_account (id, tenant_id, login_id, display_name, password_hash, must_change_password, is_admin, failed_count, created_at)
                VALUES ('a1000000-0000-4000-8000-000000000001', @t, 'test-admin-01', '試験 管理者', 'x', false, true, 0, now()),
                       ('a1000000-0000-4000-8000-000000000002', @t, 'test-user-01', '試験 太郎', 'x', false, false, 0, now())
                """, connection, transaction);
            insert.Parameters.AddWithValue("t", tenant.Value);
            await insert.ExecuteNonQueryAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        await AccessModule.MigrateAsync(database.OwnerConnectionString, Ct);

        await using var check = new NpgsqlConnection(database.OwnerConnectionString);
        await check.OpenAsync(Ct);
        await using var read = await TenantIsolation.IsolationDb.BeginForAsync(check, tenant.Value.ToString());
        await using var command = new NpgsqlCommand("SELECT u.login_id, s.roles FROM access.staff s JOIN access.user_account u ON u.id = s.user_id ORDER BY u.login_id", check, read);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<(string Login, string[] Roles)>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add((reader.GetString(0), reader.GetFieldValue<string[]>(1)));
        }

        Assert.Equal(2, rows.Count);
        Assert.Equal("test-admin-01", rows[0].Login);
        Assert.Equal(["admin"], rows[0].Roles);
        Assert.Equal("test-user-01", rows[1].Login);
        Assert.Empty(rows[1].Roles);
    }
}
