using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Orders;
using Zero.Modules.Patients;
using Zero.Modules.Platform;
using Zero.Modules.Reception;
using Zero.Modules.Records;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #540 の移行（20261211030000_PrescriptionCorrections）を、行の入った処方の表に当てる（prescriptions.md 15.15 の「架空のデータの入った DB に移行を当てる」）。
/// 臨床安全レビューの M3 で、作業コピーのアプリ（main の版で架空のデータを入れ、#540 の版に上げた）で確かめて、既存の訂正の版に前の版の番号を埋める UPDATE が
/// FORCE ROW LEVEL SECURITY の下で何も埋めず、CHECK で移行が止まることを見つけた。その形を自動の試験に残す。
/// スキーマを途中の版で止めて行を入れるので、この試験だけの使い捨ての DB を使う（StaffMigrationTests と同じ形）。架空のデータだけを使う。
/// </summary>
public sealed class Issue540MigrationTests
{
    private const string BeforeCorrections = "20261209030000_Diseases";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-139")]
    public async Task The_migration_applies_to_existing_versions_and_drafts_fills_the_previous_version_number_and_keeps_row_security_forced()
    {
        await using var database = new TestDatabase();
        await database.CreateAsync();
        var owner = database.OwnerConnectionString;
        await PlatformModule.MigrateAsync(owner, Ct);
        await AuditModule.MigrateAsync(owner, Ct);
        await TenancyModule.MigrateAsync(owner, Ct);
        await AccessModule.MigrateAsync(owner, Ct);
        await PatientsModule.MigrateAsync(owner, Ct);
        await ReceptionModule.MigrateAsync(owner, Ct);
        await RecordsModule.MigrateAsync(owner, Ct);
        var options = new DbContextOptionsBuilder<OrdersDbContext>();
        OrdersDbContext.Configure(options, owner);
        await using (var db = new OrdersDbContext(options.Options))
        {
            await db.GetService<IMigrator>().MigrateAsync(BeforeCorrections, cancellationToken: Ct);
        }

        var tenant = await TenancyModule.CreateTenantAsync(owner, TenantCode.Parse("kakuu-01"), "架空第一クリニック", Ct);
        var patient = Guid.NewGuid();
        var author = Guid.NewGuid();
        var (rx1, rx2, rx3) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (c1, c2, c3) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (v1, v2) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(Ct);
            await using var transaction = await TenantIsolation.IsolationDb.BeginForAsync(connection, tenant.Value.ToString());
            await using var insert = new NpgsqlCommand("""
                INSERT INTO orders.prescription (id, tenant_id, patient_id, encounter_id, author, create_request_id)
                VALUES (@rx1, @t, @p, gen_random_uuid(), @a, gen_random_uuid()), (@rx2, @t, @p, gen_random_uuid(), @a, gen_random_uuid()),
                       (@rx3, @t, @p, gen_random_uuid(), @a, gen_random_uuid());
                INSERT INTO orders.prescription_content (id, tenant_id, prescription_id, patient_id, dispensing, complete, created_by)
                VALUES (@c1, @t, @rx1, @p, 'outside', true, @a), (@c2, @t, @rx2, @p, 'outside', false, @a), (@c3, @t, @rx3, @p, 'outside', false, @a);
                -- 処方1：版1（下書きから確定）と、main の API では作れない訂正の版2（前の版の番号を移行が埋める）
                INSERT INTO orders.prescription_version (id, tenant_id, prescription_id, patient_id, version_number, supersedes_version_id, correction_reason, content_id,
                    content_complete, author, finalized_by, finalized_from_revision, finalize_request_id, patient_demographics_version)
                VALUES (@v1, @t, @rx1, @p, 1, NULL, NULL, @c1, true, @a, @a, 1, gen_random_uuid(), 1),
                       (@v2, @t, @rx1, @p, 2, @v1, '架空の理由：量の入力の誤り', @c1, true, @a, @a, 1, gen_random_uuid(), 1);
                INSERT INTO orders.prescription_draft (tenant_id, prescription_id, version_number, patient_id, author, content_id, revision, last_drafted_at, finalized_version_id)
                VALUES (@t, @rx1, 1, @p, @a, @c1, 2, now(), @v1);
                -- 処方2：破棄した版1の下書き。処方3：生きている版1の下書き
                INSERT INTO orders.prescription_draft (tenant_id, prescription_id, version_number, patient_id, author, content_id, revision, last_drafted_at, discarded_at, discarded_by)
                VALUES (@t, @rx2, 1, @p, @a, @c2, 1, now(), now(), @a);
                INSERT INTO orders.prescription_draft (tenant_id, prescription_id, version_number, patient_id, author, content_id, revision, last_drafted_at)
                VALUES (@t, @rx3, 1, @p, @a, @c3, 1, now());
                """, connection, transaction);
            foreach (var (name, value) in new (string, Guid)[]
            {
                ("t", tenant.Value), ("p", patient), ("a", author), ("rx1", rx1), ("rx2", rx2), ("rx3", rx3), ("c1", c1), ("c2", c2), ("c3", c3), ("v1", v1), ("v2", v2),
            })
            {
                insert.Parameters.AddWithValue(name, value);
            }

            await insert.ExecuteNonQueryAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        await OrdersModule.MigrateAsync(owner, Ct);

        await using var check = new NpgsqlConnection(owner);
        await check.OpenAsync(Ct);
        await using (var read = await TenantIsolation.IsolationDb.BeginForAsync(check, tenant.Value.ToString()))
        {
            async Task<object?> ScalarAsync(string sql)
            {
                await using var command = new NpgsqlCommand(sql, check, read);
                command.Parameters.AddWithValue("v2", v2);
                command.Parameters.AddWithValue("rx3", rx3);
                return await command.ExecuteScalarAsync(Ct);
            }

            Assert.Equal(1, await ScalarAsync("SELECT supersedes_version_number FROM orders.prescription_version WHERE id = @v2"));
            Assert.Equal(3L, await ScalarAsync("SELECT count(*) FROM orders.prescription_draft WHERE attempt_number = 1 AND base_version_id IS NULL AND create_request_id IS NULL"));
            Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM orders.prescription_draft WHERE prescription_id = @rx3 AND finalized_version_id IS NULL AND discarded_at IS NULL"));
        }

        // 移行が FORCE を外したまま残さない（行単位のセキュリティは所有者にも効く。ADR-0015）
        await using var force = new NpgsqlCommand(
            "SELECT bool_and(relforcerowsecurity) FROM pg_class WHERE oid IN ('orders.prescription_version'::regclass, 'orders.prescription_draft'::regclass, 'orders.prescription_cancellation'::regclass)", check);
        Assert.Equal(true, await force.ExecuteScalarAsync(Ct));
    }
}
