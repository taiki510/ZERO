using Microsoft.Extensions.Configuration;
using Npgsql;
using Zero.Api;
using static Zero.Api.Tests.TenantIsolation.IsolationDb;

namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// サーバー全体（またはプロセス全体）に効く変更を加えて、起動時の確かめで止まることを確かめる試験を集める。
/// 他の試験と並行に動かさない（docs/specs/db-roles.md 6.2節「起動時の確かめ」）。
/// </summary>
[CollectionDefinition(nameof(ServerWideChanges), DisableParallelization = true)]
public sealed class ServerWideChanges;

/// <summary>
/// 起動時の確かめ（ADR-0013「アプリの起動時の確かめ」）のうち、ロールの所属（サーバー全体）と、環境変数 PGOPTIONS（プロセス全体）を
/// 崩す試験（db-roles.md 6.2節の(3)・(5)、PR #104 コードレビュー推奨5、セキュリティレビュー推奨1、#105）。
/// ロールは崩した後に --bootstrap-db と同じ処理で元に戻す（余分な所属を取り除き、所属の選択肢をそろえる）。
/// 注意：並行させない集まりで守れるのは、同じテストのプロセスの中だけ。手元の開発用DB（deploy/compose.yaml の db）は
/// 作業コピーや開発用のアプリの間で共有されるので、この試験が zero_app に BYPASSRLS や pg_write_all_data を付けている間、
/// 同じサーバーにつないだ別の作業コピーのテストや開発用のアプリは揺れうる（落ちたら、この試験と重なっていないかを見る）。
/// CI はジョブごとに別のサービスのDBを使うので影響しない。
/// </summary>
[Collection(nameof(ServerWideChanges))]
public sealed class DatabaseRoleGuardServerWideTests : IAsyncLifetime
{
    private const string FictionalTenant = "b0000000-0000-4000-8000-00000000000b"; // 架空第二医療機関

    private readonly TestDatabase _db = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _db.CreateAsync();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:ZeroMigration"] = _db.OwnerConnectionString })
            .Build();
        await DatabaseMigrator.MigrateAllAsync(configuration, Ct);
        await DatabaseRoleGuard.EnsureSafeAsync(_db.ConnectionString, Ct); // 正しい状態では通る
    }

    public async ValueTask DisposeAsync() => await _db.DisposeAsync();

    private async Task AsAdminAsync(string sql)
    {
        await using var admin = new NpgsqlConnection(_db.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await ExecAsync(admin, sql);
    }

    /// <summary>ロールを --bootstrap-db と同じ処理で元に戻し、戻ったことを確かめる。</summary>
    private async Task RestoreRolesAsync()
    {
        await DatabaseBootstrapper.EnsureRolesAsync(
            _db.AdminConnectionString,
            new DatabaseBootstrapper.Passwords(TestDatabase.OwnerPassword, TestDatabase.AppPassword),
            CancellationToken.None);
        await DatabaseRoleGuard.EnsureSafeAsync(_db.ConnectionString, CancellationToken.None);
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_startup_stops_when_the_app_login_can_set_role_to_zero_app_condition3()
    {
        try
        {
            // 所属を SET TRUE で作り直す（6.2節の(5)）。所属の集合は {zero_app} のままなので、2では当たらない。
            await AsAdminAsync("REVOKE zero_app FROM zero_app_login; GRANT zero_app TO zero_app_login WITH ADMIN FALSE, INHERIT TRUE, SET TRUE");

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRoleGuard.EnsureSafeAsync(_db.ConnectionString, Ct));
            Assert.Contains("3：", ex.Message, StringComparison.Ordinal);
            Assert.Contains("zero_app", ex.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("2：", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            await RestoreRolesAsync();
        }
    }

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [InlineData("pg_write_all_data")]
    [InlineData("pg_read_all_data")]
    public async Task NFR015_2_startup_stops_when_the_app_login_has_an_extra_membership_condition2(string predefinedRole)
    {
        try
        {
            // zero_app に加えて既定の役割の一員にする（6.2節の(3)）。
            await AsAdminAsync($"GRANT {predefinedRole} TO zero_app_login WITH ADMIN FALSE, INHERIT TRUE, SET FALSE");

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRoleGuard.EnsureSafeAsync(_db.ConnectionString, Ct));
            Assert.Contains("2：", ex.Message, StringComparison.Ordinal);
            Assert.Contains(predefinedRole, ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            await RestoreRolesAsync();
        }
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_startup_stops_when_zero_app_itself_has_an_extra_membership_condition2()
    {
        try
        {
            // 受け皿の役割の側に所属を足しても、接続した利用者の所属の集合に現れる（pg_has_role は間接の所属もたどる）。
            await AsAdminAsync("GRANT pg_write_all_data TO zero_app WITH ADMIN FALSE, INHERIT TRUE, SET FALSE");

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRoleGuard.EnsureSafeAsync(_db.ConnectionString, Ct));
            Assert.Contains("2：", ex.Message, StringComparison.Ordinal);
            Assert.Contains("pg_write_all_data", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            await RestoreRolesAsync();
        }
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_startup_stops_when_zero_app_has_bypassrls_condition1()
    {
        try
        {
            // 受け皿の役割に BYPASSRLS を付ける（6.2節の(2)）。属性は一員に受け継がれないが（P2）、受け皿の側も確かめる。
            await AsAdminAsync("ALTER ROLE zero_app BYPASSRLS");

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRoleGuard.EnsureSafeAsync(_db.ConnectionString, Ct));
            Assert.Contains("1：", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            await RestoreRolesAsync();
        }
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_startup_stops_when_pgoptions_gives_the_tenant_setting_a_default()
    {
        var before = Environment.GetEnvironmentVariable("PGOPTIONS");
        try
        {
            Environment.SetEnvironmentVariable("PGOPTIONS", $"-c zero.tenant_id={FictionalTenant}");

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRoleGuard.EnsureSafeAsync(_db.ConnectionString, Ct));
            Assert.Contains("医療機関の設定：", ex.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(FictionalTenant, ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PGOPTIONS", before);
        }

        await DatabaseRoleGuard.EnsureSafeAsync(_db.ConnectionString, Ct);
    }
}
