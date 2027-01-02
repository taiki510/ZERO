using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Zero.Api.Tests.TenantIsolation;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Orders;
using Zero.Modules.Patients;
using Zero.Modules.Platform;
using Zero.Modules.Reception;
using Zero.Modules.Records;
using Zero.Modules.Tenancy;
using N = Zero.Api.Tests.Orders.Issue1629OrderNumbers;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1629（リスクA）の受入試験：依頼番号の移行（SC-15。設計メモ 3.1 の「既にある確定した指示」）。前の版のスキーマに、確定・取消・訂正・下書き・破棄のある指示を入れてから移行を当てる
/// （<see cref="Issue540MigrationTests"/> の形。所有者にも行単位のセキュリティが効くので、読み方を誤ると0件のまま黙って終わる）。実装より先に qa が書いた。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "1629")]
[Trait("Req", "REQ-411-2")]
public sealed class Issue1629OrderNumberMigrationTests : Issue533LabResultTestBase
{
    /// <summary>依頼番号の前の、最後の移行。</summary>
    private const string BeforeNumbers = "20261224010000_LabReportPreviouslyUnlinked";

    private static async Task MigrateOrdersToAsync(string owner, string migration)
    {
        var options = new DbContextOptionsBuilder<OrdersDbContext>();
        OrdersDbContext.Configure(options, owner);
        await using var db = new OrdersDbContext(options.Options);
        await db.GetService<IMigrator>().MigrateAsync(migration, cancellationToken: Ct);
    }

    /// <summary>1件の指示。versions は版ごとの確定の時刻（分。なければ下書きのまま）。</summary>
    private static async Task InsertOrderAsync(NpgsqlConnection connection, NpgsqlTransaction tx, Guid tenant, Guid order, int[] versions, bool cancelled = false, bool discarded = false)
    {
        var (patient, author, content) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var common = new (string, object)[] { ("t", tenant), ("o", order), ("p", patient), ("a", author), ("c", content) };
        await IsolationDb.ExecAsync(connection, """
            INSERT INTO orders.lab_order (id, tenant_id, patient_id, encounter_id, service_date, author, create_request_id)
            VALUES (@o, @t, @p, gen_random_uuid(), DATE '2026-12-10', @a, gen_random_uuid());
            INSERT INTO orders.lab_order_content (id, tenant_id, lab_order_id, patient_id, order_service_date, timing, destination, complete, created_by)
            VALUES (@c, @t, @o, @p, DATE '2026-12-10', 'next_visit', 'outside', true, @a);
            """, tx, common);
        Guid? previous = null;
        var firstVersion = Guid.NewGuid();
        for (var i = 0; i < versions.Length; i++)
        {
            var id = i == 0 ? firstVersion : Guid.NewGuid();
            await IsolationDb.ExecAsync(connection, """
                INSERT INTO orders.lab_order_version (id, tenant_id, lab_order_id, patient_id, version_number, supersedes_version_id, correction_reason, content_id, content_complete,
                    author, finalized_by, finalized_at, finalized_from_revision, finalize_request_id, patient_demographics_version)
                VALUES (@v, @t, @o, @p, @n, @prev::uuid, CASE WHEN @n = 1 THEN NULL ELSE '架空の理由' END, @c, true, @a, @a, TIMESTAMPTZ '2026-12-10 09:00:00+09' + @m * interval '1 minute', 1,
                    gen_random_uuid(), 1)
                """, tx, [.. common, ("v", id), ("n", i + 1), ("prev", previous is { } p ? p : DBNull.Value), ("m", versions[i])]);
            previous = id;
        }

        await IsolationDb.ExecAsync(connection, """
            INSERT INTO orders.lab_order_draft (tenant_id, lab_order_id, version_number, patient_id, author, content_id, revision, last_drafted_at, finalized_version_id, discarded_at, discarded_by)
            VALUES (@t, @o, 1, @p, @a, @c, 1, now(), @v::uuid, CASE WHEN @d THEN now() END, CASE WHEN @d THEN @a END)
            """, tx, [.. common, ("v", versions.Length > 0 ? firstVersion : DBNull.Value), ("d", discarded)]);
        if (cancelled)
        {
            await IsolationDb.ExecAsync(connection, """
                INSERT INTO orders.lab_order_cancellation (tenant_id, lab_order_id, patient_id, author, cancelled_version_id, cancelled_version_number, cause, reason, cancelled_by, cancel_request_id)
                VALUES (@t, @o, @p, @a, @v, @n, 'mixup', '架空の理由', @a, gen_random_uuid())
                """, tx, [.. common, ("v", previous!.Value), ("n", versions.Length)]);
        }
    }

    [Fact]
    public async Task SC15_the_migration_numbers_every_finalized_order_including_cancelled_ones_per_clinic_in_the_order_of_their_first_finalization()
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
        await MigrateOrdersToAsync(owner, BeforeNumbers);

        var clinicA = (await TenancyModule.CreateTenantAsync(owner, TenantCode.Parse("kakuu-01"), "架空第一クリニック", Ct)).Value;
        var clinicB = (await TenancyModule.CreateTenantAsync(owner, TenantCode.Parse("kakuu-02"), "架空第二クリニック", Ct)).Value;
        var clinicC = (await TenancyModule.CreateTenantAsync(owner, TenantCode.Parse("kakuu-03"), "架空第三クリニック", Ct)).Value;
        var o = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToArray();
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(Ct);
            async Task InAsync(Guid tenant, Func<NpgsqlTransaction, Task> insert)
            {
                await using var tx = await IsolationDb.BeginForAsync(connection, tenant.ToString());
                await insert(tx);
                await tx.CommitAsync(Ct);
            }

            await InAsync(clinicA, async tx =>
            {
                await InsertOrderAsync(connection, tx, clinicA, o[0], [30]); // 先に作り、最後に確定した
                await InsertOrderAsync(connection, tx, clinicA, o[1], [10], cancelled: true); // 最初に確定し、取り消した
                await InsertOrderAsync(connection, tx, clinicA, o[2], [20, 40]); // 訂正の版の時刻でなく、最初の確定で並べる（訂正の版は今の API では作れないが、表は持てる）
                await InsertOrderAsync(connection, tx, clinicA, o[3], []); // 下書き
                await InsertOrderAsync(connection, tx, clinicA, o[4], [], discarded: true);
            });
            await InAsync(clinicB, async tx =>
            {
                await InsertOrderAsync(connection, tx, clinicB, o[5], [25]); // 医療機関 A の確定の間の時刻
                await InsertOrderAsync(connection, tx, clinicB, o[6], [35]);
            });
            await InAsync(clinicC, tx => InsertOrderAsync(connection, tx, clinicC, o[7], [])); // 確定した指示がない
        }

        await OrdersModule.MigrateAsync(owner, Ct);

        foreach (var (order, body) in new (Guid, long?)[] { (o[1], 1), (o[2], 2), (o[0], 3), (o[3], null), (o[4], null), (o[5], 1), (o[6], 2), (o[7], null) })
            Assert.Equal(body is { } b ? N.OfBody(b) : null, await N.FindAsync(database, order.ToString()));
        await N.AssertContiguousAsync(database, clinicA, 3);
        await N.AssertContiguousAsync(database, clinicB, 2);
        await N.AssertContiguousAsync(database, clinicC, 0);

        // 移行が FORCE を外したまま残さない（行単位のセキュリティは所有者にも効く。ADR-0015）
        await using var check = new NpgsqlConnection(owner);
        await check.OpenAsync(Ct);
        Assert.Equal(true, await IsolationDb.ScalarAsync(check,
            "SELECT bool_and(relforcerowsecurity AND relrowsecurity) FROM pg_class WHERE oid IN ('orders.lab_order'::regclass, 'orders.lab_order_version'::regclass, 'orders.lab_order_number'::regclass, 'orders.lab_order_number_counter'::regclass)"));
    }

    /// <summary>
    /// 移行の後の確定が、移行で付けた番号の続きになり、移行で付けた番号でも結果が結び付く。アプリで作った記録を、番号の前の版のスキーマに戻してから当て直す。
    /// </summary>
    [Fact]
    public async Task SC15_after_the_migration_the_next_finalization_continues_the_sequence_and_a_result_with_a_migrated_number_is_linked()
    {
        var c = await LrSetupAsync();
        var draft = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await CancelLabAsync(c.S.Physician, c.O2, c.P2, c.E2, c.V2)).StatusCode);
        await MigrateOrdersToAsync(Root.Database.OwnerConnectionString, BeforeNumbers);
        Assert.Equal(false, await ScalarAdminAsync("SELECT to_regclass('orders.lab_order_number') IS NOT NULL")); // 番号のない版に戻ったこと
        await OrdersModule.MigrateAsync(Root.Database.OwnerConnectionString, Ct);

        Assert.Equal((13L, 21L, null), (await N.FindAsync(Root.Database, c.O1), await N.FindAsync(Root.Database, c.O2), await N.FindAsync(Root.Database, draft.LabOrderId)));
        var (next, _) = await FinalizedLabAsync(c.S, c.M, c.P2, c.E2);
        Assert.Equal("K0000037", await N.TextOfAsync(Root.Database, next));
        await N.AssertContiguousAsync(Root.Database, c.S.Tenant.Id, 3);
        var imported = await ImportOkAsync(c.S.Clerk, File([R("MG-1", "K0000013", c.N1, c.Today), R("MG-2", "K0000021", c.N2, c.Today, person: 2), R("MG-3", "K0000037", c.N2, c.Today, person: 2)]));
        Assert.Equal((2, 1), ((int)imported["linkedCount"]!, (int)imported["unmatchedCount"]!));
        Assert.Equal((null, "order-cancelled", null), (await ReasonOfAsync(c, "MG-1"), await ReasonOfAsync(c, "MG-2"), await ReasonOfAsync(c, "MG-3")));
    }
}
