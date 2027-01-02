using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Npgsql;
using Zero.Api;

namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 行単位のセキュリティが効く前提（ADR-0013・ADR-0015、設計メモ 5節）を、起動・移行・初期化の入口で守ることの試験。
/// 起動時の確かめの条件ごとの試験は DatabaseRoleGuardConditionTests（並行してよいもの）と DatabaseRoleGuardServerWideTests（並行させないもの）にある（#105）。
/// </summary>
[TestClass(DisableParallelization = true)] // 1つのアプリ・DBをクラスの試験で共有するので、ほかの試験と重ねない（TestParallelization.cs、#380）
public sealed class DatabaseRoleGuardTests(ZeroApiFactory factory) : IClassFixture<ZeroApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_startup_accepts_the_app_login_and_refuses_the_owner_and_the_superuser()
    {
        using var client = factory.CreateClient(); // アプリを起動する（移行は当て済み）（ここで実行用の利用者の確かめも通っている）

        await DatabaseRoleGuard.EnsureSafeAsync(factory.Database.ConnectionString, Ct);

        var asOwner = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRoleGuard.EnsureSafeAsync(factory.Database.OwnerConnectionString, Ct));
        // 取り込みのために zero_owner を zero_app の一員にした（#1634、ADR-0069）ので、2（所属が zero_app だけでない）には当たらない。
        // 所有者は、切り替えられる役割がある（3）・表を所有している（5）の両方で拒まれる。
        Assert.Contains("3：zero_owner が SET ROLE で切り替えられる役割がある（zero_app", asOwner.Message, StringComparison.Ordinal);
        Assert.Contains("5：zero_owner か zero_app が所有するものがある", asOwner.Message, StringComparison.Ordinal);
        var asAdmin = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRoleGuard.EnsureSafeAsync(factory.Database.AdminConnectionString, Ct));
        Assert.Contains("1：", asAdmin.Message, StringComparison.Ordinal); // スーパーユーザー
        Assert.Contains("4：", asAdmin.Message, StringComparison.Ordinal); // DBの所有者
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_migration_refuses_any_user_other_than_the_owner()
    {
        foreach (var connectionString in new[] { factory.Database.AdminConnectionString, factory.Database.ConnectionString })
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:ZeroMigration"] = connectionString })
                .Build();
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseMigrator.MigrateAllAsync(configuration, Ct));
            Assert.Contains("移行は zero_owner で動かします", ex.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public void NFR015_2_outside_development_and_testing_the_app_refuses_migration_and_admin_credentials()
    {
        var production = new HostingEnvironment { EnvironmentName = Environments.Production };
        foreach (var name in new[] { "ZeroMigration", "ZeroAdmin" })
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { [$"ConnectionStrings:{name}"] = "Host=localhost" })
                .Build();
            Assert.Throws<InvalidOperationException>(() => DatabaseRoleGuard.EnsureNoExtraCredentials(configuration, production));
            DatabaseRoleGuard.EnsureNoExtraCredentials(configuration, new HostingEnvironment { EnvironmentName = "Testing" });
        }
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_bootstrap_stops_without_changes_when_the_database_is_owned_by_the_app_login()
    {
        var name = $"zero_test_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(factory.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await IsolationDb.ExecAsync(admin, $"CREATE DATABASE \"{name}\" OWNER zero_app_login");
        try
        {
            var target = new NpgsqlConnectionStringBuilder(factory.Database.AdminConnectionString) { Database = name }.ConnectionString;
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                DatabaseBootstrapper.RunAsync(target, new DatabaseBootstrapper.Passwords(null, null), Ct));
            Assert.Contains("DBの所有者が zero_app_login", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await IsolationDb.ExecAsync(admin, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
        }
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public void NFR015_2_passwords_are_sent_as_scram_verifiers_not_plain_text()
    {
        var verifier = DatabaseBootstrapper.ScramSha256Verifier("zero_app_dev");

        Assert.Matches(@"^SCRAM-SHA-256\$4096:[A-Za-z0-9+/=]{24}\$[A-Za-z0-9+/=]{44}:[A-Za-z0-9+/=]{44}$", verifier);
        Assert.DoesNotContain("zero_app_dev", verifier, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => DatabaseBootstrapper.ScramSha256Verifier("全角のパスワード"));
    }
}
