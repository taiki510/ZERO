using Npgsql;
using static Zero.Api.Tests.TenantIsolation.IsolationDb;

namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 設計メモ 7.1節の1〜7。実行用のDB利用者で、アプリを通さずに直接つなぎ、
/// 「いまの医療機関」が未設定なら1行も返らず、設定すればその医療機関の行だけが見えることを確かめる。
/// </summary>
public sealed class TenantRowSecurityTests(ZeroApiFactory factory) : IClassFixture<ZeroApiFactory>
{
    private const string Count = "SELECT count(*) FROM isolation_probe.record";

    private async Task<NpgsqlConnection> PrepareAppAsync()
    {
        var db = new IsolationDb(factory);
        await using (var owner = await db.OpenOwnerAsync()) await CreateProbeTableAsync(owner);
        return await db.OpenAppAsync();
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_unset_tenant_returns_no_rows_and_empty_string_returns_no_rows()
    {
        await using var app = await PrepareAppAsync();

        await using (var tx = await BeginForAsync(app, null))
            Assert.Equal(0L, await ScalarAsync(app, Count, tx));
        await using (var tx = await BeginForAsync(app, ""))
            Assert.Equal(0L, await ScalarAsync(app, Count, tx));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-703-3")]
    public async Task REQ703_3_tenant_A_sees_only_A_rows_and_tenant_B_only_B_rows()
    {
        await using var app = await PrepareAppAsync();

        await using (var tx = await BeginForAsync(app, TenantA.ToString()))
        {
            Assert.Equal(1L, await ScalarAsync(app, Count, tx));
            Assert.Equal(0L, await ScalarAsync(app, Count + " WHERE tenant_id = @b", tx, ("b", TenantB)));
        }

        await using (var tx = await BeginForAsync(app, TenantB.ToString()))
            Assert.Equal("架空B-1", await ScalarAsync(app, "SELECT note FROM isolation_probe.record", tx));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_insert_without_tenant_or_for_another_tenant_is_rejected()
    {
        await using var app = await PrepareAppAsync();
        const string insert = "INSERT INTO isolation_probe.record (tenant_id, note) VALUES (@t, '架空')";

        await using (var tx = await BeginForAsync(app, null))
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(app, insert, tx, ("t", TenantA)));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        }

        await using (var tx = await BeginForAsync(app, TenantA.ToString()))
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(app, insert, tx, ("t", TenantB)));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        }
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-703-2")]
    public async Task REQ703_2_update_and_delete_of_another_tenants_row_affect_zero_rows()
    {
        await using var app = await PrepareAppAsync();

        await using (var tx = await BeginForAsync(app, TenantA.ToString()))
        {
            Assert.Equal(0, await ExecAsync(app, "UPDATE isolation_probe.record SET note = 'x' WHERE tenant_id = @b", tx, ("b", TenantB)));
            Assert.Equal(0, await ExecAsync(app, "DELETE FROM isolation_probe.record WHERE tenant_id = @b", tx, ("b", TenantB)));
            // 自分の行の医療機関IDを他へ付け替えることもできない。
            var ex = await Assert.ThrowsAsync<PostgresException>(() =>
                ExecAsync(app, "UPDATE isolation_probe.record SET tenant_id = @b", tx, ("b", TenantB)));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        }

        await using (var tx = await BeginForAsync(app, TenantB.ToString()))
        {
            Assert.Equal(1L, await ScalarAsync(app, Count, tx));
            Assert.Equal("架空B-1", await ScalarAsync(app, "SELECT note FROM isolation_probe.record", tx));
        }
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_a_value_that_is_not_a_guid_makes_the_query_fail()
    {
        await using var app = await PrepareAppAsync();

        await using var tx = await BeginForAsync(app, "not-a-guid");
        await Assert.ThrowsAsync<PostgresException>(() => ScalarAsync(app, Count, tx));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_the_setting_does_not_survive_commit_on_a_reused_pooled_connection()
    {
        // 専用のデータソースで、プールの大きさ1：次の要求は同じ物理接続を使い回す（設計メモ 7.1節の6・10）。
        // 他の試験のクラスの後片付け（ClearAllPools）に巻き込まれないよう、共有のプールは使わない。
        var db = new IsolationDb(factory);
        await using (var owner = await db.OpenOwnerAsync()) await CreateProbeTableAsync(owner);
        await using var dataSource = db.CreateAppDataSource(1);

        object? pid;
        await using (var app = await dataSource.OpenConnectionAsync(TestContext.Current.CancellationToken))
        {
            pid = await ScalarAsync(app, "SELECT pg_backend_pid()");
            await using (var tx = await BeginForAsync(app, TenantA.ToString()))
            {
                Assert.Equal(1L, await ScalarAsync(app, Count, tx));
                await tx.CommitAsync(TestContext.Current.CancellationToken);
            }

            // 同じ接続で、設定し直さずに照会する。
            await using (var tx = await BeginForAsync(app, null))
                Assert.Equal(0L, await ScalarAsync(app, Count, tx));
        }

        // 接続を返して取り直しても、前の医療機関は残らない。続けて B の範囲では B の行だけが返る。
        await using var again = await dataSource.OpenConnectionAsync(TestContext.Current.CancellationToken);
        Assert.Equal(pid, await ScalarAsync(again, "SELECT pg_backend_pid()")); // 同じ物理接続を使い回していること
        await using (var tx = await BeginForAsync(again, null))
            Assert.Equal(0L, await ScalarAsync(again, Count, tx));
        await using (var tx = await BeginForAsync(again, TenantB.ToString()))
            Assert.Equal("架空B-1", await ScalarAsync(again, "SELECT note FROM isolation_probe.record", tx));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_force_row_security_applies_to_the_owner_too()
    {
        await using var owner = await new IsolationDb(factory).OpenOwnerAsync();
        await CreateProbeTableAsync(owner);

        await using (var tx = await BeginForAsync(owner, null))
        {
            Assert.Equal(0L, await ScalarAsync(owner, Count, tx));
            // 補助（FORCE を外して戻す）を通さない書き換えは、エラーにならず0行を対象にする（3.4節）。
            Assert.Equal(0, await ExecAsync(owner, "UPDATE isolation_probe.record SET note = 'x'", tx));
        }

        await using (var tx = await BeginForAsync(owner, TenantA.ToString()))
            Assert.Equal(1L, await ScalarAsync(owner, Count, tx));
    }
}
