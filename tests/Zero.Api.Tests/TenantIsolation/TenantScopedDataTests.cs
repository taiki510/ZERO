using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using static Zero.Api.Tests.TenantIsolation.IsolationDb;

namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 設計メモ 7.1節の8〜10・12と、3.2・3.3・3.4・4.2節（Kernel の分離の仕組み）。アプリの側の守り（共通フィルタ・照会の割り込み・保存の前の処理）と、
/// DB の側の守り（行単位のセキュリティ）を、片方ずつ外した状態とも比べて確かめる。試験用の表 kernel_probe.item を作るので、このクラスのDBは他と共有しない。
/// </summary>
[TestClass(DisableParallelization = true)] // 1つのアプリ・DBをクラスの試験で共有するので、ほかの試験と重ねない（TestParallelization.cs、#380）
public sealed class TenantScopedDataTests(ZeroApiFactory factory) : IClassFixture<ZeroApiFactory>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TenantId A = new(TenantA);
    private static readonly TenantId B = new(TenantB);

    /// <summary>KernelProbe.CreateAsync が入れた行（A・B の1行ずつ）。同じクラスの他の試験が足した行と混ぜずに数える。</summary>
    private const string BaseRowsSql = "note IN ('架空A', '架空B')";

    private static IQueryable<ProbeItem> BaseRows(IQueryable<ProbeItem> items) => items.Where(i => i.Note == "架空A" || i.Note == "架空B");

    public async ValueTask InitializeAsync()
    {
        await using var owner = await new IsolationDb(factory).OpenOwnerAsync();
        if (await ScalarAsync(owner, "SELECT to_regclass('kernel_probe.item')::text") is DBNull)
        {
            await KernelProbe.CreateAsync(owner);
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private ServiceProvider AppServices(int? maxPoolSize = null)
    {
        var builder = new NpgsqlConnectionStringBuilder(factory.Database.ConnectionString);
        if (maxPoolSize is { } size)
        {
            builder.MaxPoolSize = size;
        }

        return KernelProbe.CreateServices(builder.ConnectionString);
    }

    private static async Task<(AsyncServiceScope Scope, ProbeDbContext Db, IUnitOfWork Uow, ITenantContext Tenant)> OpenAsync(ServiceProvider services, TenantId? tenant, bool begin = true)
    {
        var scope = services.CreateAsyncScope();
        var tenantContext = scope.ServiceProvider.GetRequiredService<ITenantContext>();
        if (tenant is { } t)
        {
            await tenantContext.SetAsync(t, Ct);
        }

        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        if (begin)
        {
            await uow.BeginAsync(Ct);
        }

        return (scope, scope.ServiceProvider.GetRequiredService<ProbeDbContext>(), uow, tenantContext);
    }

    private async Task<long> CountAsAdminAsync(string where = BaseRowsSql)
    {
        await using var admin = new NpgsqlConnection(factory.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        return (long)(await ScalarAsync(admin, $"SELECT count(*) FROM kernel_probe.item WHERE {where}"))!;
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_without_a_tenant_the_dbcontext_query_fails_and_without_the_filter_row_security_returns_no_rows()
    {
        await using var services = AppServices();
        var (scope, db, _, _) = await OpenAsync(services, null);
        await using var _s = scope;

        // アプリの側：共通フィルタの値が作れないので照会そのものが失敗する（0行のまま進まない）。
        await Assert.ThrowsAsync<InvalidOperationException>(() => BaseRows(db.Items).CountAsync(Ct));
        // DB の側：共通フィルタを外しても、行単位のセキュリティで0行。
        Assert.Equal(0, await db.Items.IgnoreQueryFilters().CountAsync(Ct)); // 未設定なら、どの行も見えない
        // 比べるため：行単位のセキュリティを越える管理者（スーパーユーザー）には、A・B の行が見える。
        Assert.Equal(2, await CountAsAdminAsync());
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_the_query_filter_and_row_security_each_limit_results_to_the_current_tenant()
    {
        // 両方が効く（実行用の利用者）：A の行だけ。共通フィルタを外しても行単位のセキュリティで A の行だけ。
        await using (var services = AppServices())
        {
            var (scope, db, _, _) = await OpenAsync(services, A);
            await using var _s = scope;
            Assert.Equal(["架空A"], await BaseRows(db.Items).Select(i => i.Note).ToListAsync(Ct));
            Assert.Equal(["架空A"], await BaseRows(db.Items.IgnoreQueryFilters()).Select(i => i.Note).ToListAsync(Ct));
        }

        // 共通フィルタだけが効く（行単位のセキュリティを越える管理者の接続）：フィルタがあれば A の行だけ、外せば全部。
        await using (var services = KernelProbe.CreateServices(factory.Database.AdminConnectionString))
        {
            var (scope, db, _, _) = await OpenAsync(services, A);
            await using var _s = scope;
            Assert.Equal(["架空A"], await BaseRows(db.Items).Select(i => i.Note).ToListAsync(Ct));
            Assert.Equal(2, await BaseRows(db.Items.IgnoreQueryFilters()).CountAsync(Ct));
        }
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_a_query_outside_the_unit_of_work_transaction_throws()
    {
        await using var services = AppServices();

        // 作業の単位を始めずに照会（DbContext が自分で接続を開こうとする）。
        var (scope, db, uow, _) = await OpenAsync(services, A, begin: false);
        await using (scope)
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => BaseRows(db.Items.IgnoreQueryFilters()).CountAsync(Ct));
            Assert.Contains("作業の単位のトランザクションの外", ex.Message, StringComparison.Ordinal);

            // コミットした後（接続は開いたまま、トランザクションはない）に照会。
            await uow.BeginAsync(Ct);
            Assert.Equal(1, await BaseRows(db.Items).CountAsync(Ct));
            await uow.CommitAsync(Ct);
            ex = await Assert.ThrowsAsync<InvalidOperationException>(() => BaseRows(db.Items).CountAsync(Ct));
            Assert.Contains("作業の単位のトランザクションの外", ex.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_the_setting_does_not_leak_through_the_kernel_pool_with_or_without_the_unit_of_work()
    {
        // プールの大きさ1：どの範囲も同じ物理接続を使い回す（設計メモ 7.1節の10）。
        await using var services = AppServices(maxPoolSize: 1);

        object? pid;
        {
            var (scope, db, uow, _) = await OpenAsync(services, A);
            await using var _s = scope;
            pid = await ScalarAsync((NpgsqlConnection)uow.Connection, "SELECT pg_backend_pid()", (NpgsqlTransaction)uow.Transaction);
            Assert.Equal(1, await BaseRows(db.Items).CountAsync(Ct));
            await uow.CommitAsync(Ct);
        }

        {
            var (scope, db, uow, _) = await OpenAsync(services, null);
            await using var _s = scope;
            Assert.Equal(pid, await ScalarAsync((NpgsqlConnection)uow.Connection, "SELECT pg_backend_pid()", (NpgsqlTransaction)uow.Transaction));
            Assert.Equal(0, await db.Items.IgnoreQueryFilters().CountAsync(Ct)); // 未設定なら、どの行も見えない
        }

        {
            var (scope, db, _, _) = await OpenAsync(services, B);
            await using var _s = scope;
            Assert.Equal(["架空B"], await BaseRows(db.Items.IgnoreQueryFilters()).Select(i => i.Note).ToListAsync(Ct));
        }

        // 作業の単位を通さない生の ADO.NET（Kernel の NpgsqlDataSource から直接開いた接続）でも、前の医療機関は残らない。
        var dataSource = services.GetRequiredService<NpgsqlDataSource>();
        await using var raw = await dataSource.OpenConnectionAsync(Ct);
        Assert.Equal(pid, await ScalarAsync(raw, "SELECT pg_backend_pid()"));
        Assert.Equal(0L, await ScalarAsync(raw, "SELECT count(*) FROM kernel_probe.item"));
        Assert.Equal(DBNull.Value, await ScalarAsync(raw, "SELECT NULLIF(current_setting('zero.tenant_id', true), '')"));
    }

    [Fact]
    [Trait("Req", "NFR-015-3")]
    public async Task NFR015_3_added_rows_get_the_current_tenant_and_the_tenant_of_a_row_cannot_be_changed()
    {
        await using var services = AppServices();
        var note = $"架空A-追加-{Guid.NewGuid():N}";

        {
            var (scope, db, uow, _) = await OpenAsync(services, A);
            await using var _s = scope;
            db.Items.Add(new ProbeItem { Note = note });
            await db.SaveChangesAsync(Ct);
            await uow.CommitAsync(Ct);
        }

        Assert.Equal(1, await CountAsAdminAsync($"note = '{note}' AND tenant_id = '{TenantA}'"));

        {
            var (scope, db, _, _) = await OpenAsync(services, A);
            await using var _s = scope;
            var item = await db.Items.SingleAsync(i => i.Note == note, Ct);
            db.Entry(item).Property(i => i.TenantId).CurrentValue = B;
            var ex = Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
            Assert.Contains("医療機関IDは変えられません", ex.Message, StringComparison.Ordinal);
        }

        {
            // 別の医療機関の行として追加しようとしても拒む。
            var (scope, db, _, _) = await OpenAsync(services, A);
            await using var _s = scope;
            var item = new ProbeItem { Note = "架空" };
            db.Items.Add(item);
            db.Entry(item).Property(i => i.TenantId).CurrentValue = B;
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Ct));
        }

        {
            // 医療機関が未設定なら、追加は保存の前に失敗する（9節）。
            var (scope, db, _, _) = await OpenAsync(services, null);
            await using var _s = scope;
            db.Items.Add(new ProbeItem { Note = "架空" });
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Ct));
        }
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_the_failure_transaction_sets_the_tenant_again_and_records_in_that_tenant()
    {
        // 設計メモ 7.1節の12：業務のトランザクションを取り消した後の新しいトランザクションで、医療機関が設定し直される。
        await using var services = AppServices();
        var business = $"架空-業務-{Guid.NewGuid():N}";
        var failure = $"架空-失敗の記録-{Guid.NewGuid():N}";

        var (scope, db, uow, _) = await OpenAsync(services, A);
        await using (scope)
        {
            db.Items.Add(new ProbeItem { Note = business });
            await db.SaveChangesAsync(Ct);

            object? settingInNewTransaction = null;
            await uow.RunInNewTransactionAsync(async (connection, transaction, ct) =>
            {
                settingInNewTransaction = await ScalarAsync((NpgsqlConnection)connection, "SELECT current_setting('zero.tenant_id', true)", (NpgsqlTransaction)transaction);
                await ExecAsync((NpgsqlConnection)connection, "INSERT INTO kernel_probe.item (tenant_id, note) VALUES (@t, @n)", (NpgsqlTransaction)transaction, ("t", TenantA), ("n", failure));
            }, Ct);

            Assert.Equal(TenantA.ToString(), settingInNewTransaction);
        }

        Assert.Equal(0, await CountAsAdminAsync($"note = '{business}'")); // 業務の書き込みは取り消された
        Assert.Equal(1, await CountAsAdminAsync($"note = '{failure}' AND tenant_id = '{TenantA}'"));
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_rows_added_but_not_saved_before_the_rollback_are_not_written_by_the_failure_transaction()
    {
        // 業務の処理で Add したまま保存せずに失敗し、失敗の記録を同じ DbContext で保存する場合。業務の行は書き込まれない。
        await using var services = AppServices();
        var business = $"架空-業務-未保存-{Guid.NewGuid():N}";
        var failure = $"架空-失敗の記録-{Guid.NewGuid():N}";

        var (scope, db, uow, _) = await OpenAsync(services, A);
        await using (scope)
        {
            db.Items.Add(new ProbeItem { Note = business });

            await uow.RunInNewTransactionAsync(async (_, _, ct) =>
            {
                db.Items.Add(new ProbeItem { Note = failure });
                await db.SaveChangesAsync(ct);
            }, Ct);
        }

        Assert.Equal(0, await CountAsAdminAsync($"note = '{business}'"));
        Assert.Equal(1, await CountAsAdminAsync($"note = '{failure}' AND tenant_id = '{TenantA}'"));
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_rows_whose_save_failed_are_not_written_by_the_failure_transaction()
    {
        // 業務の保存が失敗（主キーの重複）した後、失敗の記録を同じ DbContext で保存する場合。業務の行は書き込まれない。
        await using var services = AppServices();
        var business = $"架空-業務-保存失敗-{Guid.NewGuid():N}";
        var failure = $"架空-失敗の記録-{Guid.NewGuid():N}";

        var (scope, db, uow, _) = await OpenAsync(services, A);
        await using (scope)
        {
            var existingId = await db.Items.Where(i => i.Note == "架空A").Select(i => i.Id).SingleAsync(Ct);
            db.Items.Add(new ProbeItem { Note = business });
            db.Items.Add(new ProbeItem { Id = existingId, Note = business }); // 既存の行と同じ主キー
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));

            await uow.RunInNewTransactionAsync(async (_, _, ct) =>
            {
                db.Items.Add(new ProbeItem { Note = failure });
                await db.SaveChangesAsync(ct);
            }, Ct);
        }

        Assert.Equal(0, await CountAsAdminAsync($"note = '{business}'"));
        Assert.Equal(1, await CountAsAdminAsync($"note = '{failure}' AND tenant_id = '{TenantA}'"));
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_after_a_rollback_find_does_not_return_the_rolled_back_row()
    {
        // 保存に成功してから取り消した行を、同じ要求の中の Find が「ある」として返さない。
        await using var services = AppServices();
        var business = $"架空-業務-取り消し-{Guid.NewGuid():N}";

        var (scope, db, uow, _) = await OpenAsync(services, A);
        await using (scope)
        {
            var item = new ProbeItem { Note = business };
            db.Items.Add(item);
            await db.SaveChangesAsync(Ct);
            var id = item.Id;
            Assert.NotEqual(Guid.Empty, id);

            await uow.RollbackAsync(Ct);
            Assert.Empty(db.ChangeTracker.Entries());

            await uow.BeginAsync(Ct);
            Assert.Null(await db.Items.FindAsync([id], Ct));
            await uow.RollbackAsync(Ct);
        }

        Assert.Equal(0, await CountAsAdminAsync($"note = '{business}'"));
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_when_the_failure_record_work_throws_the_new_transaction_is_rolled_back_and_closed()
    {
        await using var services = AppServices();
        var failure = $"架空-失敗の記録-例外-{Guid.NewGuid():N}";

        var (scope, db, uow, _) = await OpenAsync(services, A);
        await using (scope)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => uow.RunInNewTransactionAsync(async (connection, transaction, ct) =>
            {
                await ExecAsync((NpgsqlConnection)connection, "INSERT INTO kernel_probe.item (tenant_id, note) VALUES (@t, @n)", (NpgsqlTransaction)transaction, ("t", TenantA), ("n", failure));
                throw new InvalidOperationException("架空の失敗");
            }, Ct));

            Assert.False(uow.IsActive); // 開いたままにしない
            Assert.Empty(db.ChangeTracker.Entries());
        }

        Assert.Equal(0, await CountAsAdminAsync($"note = '{failure}'"));
    }

    [Fact]
    [Trait("Req", "REQ-703-5")]
    public async Task REQ703_5_setting_the_tenant_at_the_login_entrance_applies_it_to_the_open_transaction_once()
    {
        // 設計メモ 3.3節の2：未設定でトランザクションを始めた後に医療機関が決まったら、開いているトランザクションにも設定し直す。
        await using var services = AppServices();
        var (scope, db, _, tenant) = await OpenAsync(services, null);
        await using (scope)
        {
            Assert.Equal(0, await db.Items.IgnoreQueryFilters().CountAsync(Ct)); // 未設定なら、どの行も見えない

            await tenant.SetAsync(A, Ct);

            Assert.Equal(["架空A"], await BaseRows(db.Items).Select(i => i.Note).ToListAsync(Ct));
            await Assert.ThrowsAsync<InvalidOperationException>(() => tenant.SetAsync(B, Ct));
        }
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_a_tenant_scoped_dbcontext_with_an_entity_that_is_not_tenant_scoped_fails_to_build()
    {
        var services = new ServiceCollection();
        services.AddZeroKernelForModelOnly(factory.Database.ConnectionString);
        services.AddTenantScopedDbContext<MisconfiguredProbeDbContext>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var ex = Assert.Throws<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<MisconfiguredProbeDbContext>().Model);
        Assert.Contains("ITenantScoped を実装していません", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_the_migration_helper_creates_exactly_the_specified_policy_and_the_rewrite_helper_restores_force()
    {
        await using var owner = await new IsolationDb(factory).OpenOwnerAsync();

        // EnableTenantIsolation の出力（KernelProbe.CreateAsync で当てた）が、目録の試験の完全一致を通る。
        Assert.Empty(await TenantCatalogTests.FindRowSecurityProblemsAsync(owner, ["kernel_probe.item"]));

        // WithoutForcedRowSecurity：同じトランザクションの中で FORCE を外して書き換え、FORCE に戻す（3.4節）。
        var marker = $"-{Guid.NewGuid():N}";
        await using (var tx = await owner.BeginTransactionAsync(Ct))
        {
            var statements = KernelProbe.SqlOf(m => m.WithoutForcedRowSecurity(KernelProbe.Schema, KernelProbe.Table, $"UPDATE kernel_probe.item SET note = note || '{marker}' WHERE note IN ('架空A', '架空B')"));
            Assert.Equal(3, statements.Count);
            var affected = new List<int>();
            foreach (var sql in statements)
            {
                affected.Add(await ExecAsync(owner, sql, tx));
            }

            Assert.Equal(2, affected[1]); // 補助を通せば、医療機関を設定しなくても全医療機関の行が対象になる

            // 補助が FORCE を付け直したことは、取り消す前に同じトランザクションの中で確かめる
            // （取り消せば FORCE は必ず元に戻るので、取り消した後に見ても補助の働きは確かめられない）。
            Assert.Equal(true, await ScalarAsync(owner, "SELECT relforcerowsecurity FROM pg_class WHERE oid = 'kernel_probe.item'::regclass", tx));
            await tx.RollbackAsync(Ct); // 他の試験のために戻す
        }

        Assert.Throws<ArgumentException>(() => KernelProbe.SqlOf(m => m.EnableTenantIsolation("kernel_probe", "item; DROP TABLE x")));
    }
}

internal static class KernelProbeServiceCollectionExtensions
{
    /// <summary>モデルを作るだけの試験用（DBにはつながない）。</summary>
    public static IServiceCollection AddZeroKernelForModelOnly(this IServiceCollection services, string connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Zero"] = connectionString })
            .Build();
        return services.AddZeroKernel(configuration);
    }
}
