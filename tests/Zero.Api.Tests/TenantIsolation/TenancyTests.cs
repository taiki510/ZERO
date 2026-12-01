using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Api;
using Zero.Modules.Tenancy;
using static Zero.Api.Tests.TenantIsolation.IsolationDb;

namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 医療機関の台帳（docs/specs/tenant-isolation.md 3.3・4.1節、m2-modules.md 4節の Tenancy）。架空の医療機関だけを使う。
/// </summary>
public sealed class TenancyTests(ZeroApiFactory factory) : IClassFixture<ZeroApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TenantCode UniqueCode(string prefix) => TenantCode.Parse($"{prefix}-{Guid.NewGuid():N}"[..20]);

    [Fact]
    [Trait("Req", "NFR-015-3")]
    public async Task NFR015_3_a_created_tenant_is_found_by_code_only_while_active()
    {
        using var client = factory.CreateClient();
        var code = UniqueCode("kakuu-a");
        var id = await TenancyModule.CreateTenantAsync(factory.Database.OwnerConnectionString, code, "架空第一医療機関", Ct);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var directory = scope.ServiceProvider.GetRequiredService<ITenantDirectory>();
            Assert.Equal(id, await directory.FindActiveByCodeAsync(code, Ct));
            Assert.True(await directory.IsActiveAsync(id, Ct));
            Assert.Null(await directory.FindActiveByCodeAsync(UniqueCode("kakuu-none"), Ct));
        }

        Assert.True(await TenancyModule.DeactivateTenantAsync(factory.Database.OwnerConnectionString, code, Ct));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var directory = scope.ServiceProvider.GetRequiredService<ITenantDirectory>();
            // 無効と存在しないの区別を返さない（3.3節の3）。
            Assert.Null(await directory.FindActiveByCodeAsync(code, Ct));
            Assert.False(await directory.IsActiveAsync(id, Ct));
        }
    }

    [Fact]
    [Trait("Req", "NFR-015-3")]
    public async Task NFR015_3_tenant_codes_are_unique_and_the_database_enforces_the_code_format()
    {
        using var client = factory.CreateClient();
        var code = UniqueCode("kakuu-b");
        await TenancyModule.CreateTenantAsync(factory.Database.OwnerConnectionString, code, "架空第二医療機関", Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TenancyModule.CreateTenantAsync(factory.Database.OwnerConnectionString, code, "架空第三医療機関", Ct));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            TenancyModule.CreateTenantAsync(factory.Database.OwnerConnectionString, UniqueCode("kakuu-c"), "  ", Ct));

        // アプリを通さずに書いても、DB の制約が形式の誤りと空の GUID を拒む。
        await using var owner = await new IsolationDb(factory).OpenOwnerAsync();
        var bad = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(owner,
            "INSERT INTO tenancy.tenant (id, code, display_name, status) VALUES (gen_random_uuid(), 'Bad Code', '架空', 'active')"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, bad.SqlState);
        var empty = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(owner,
            "INSERT INTO tenancy.tenant (id, code, display_name, status) VALUES ('00000000-0000-0000-0000-000000000000', 'kakuu-empty', '架空', 'active')"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, empty.SqlState);
        var status = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(owner,
            "INSERT INTO tenancy.tenant (id, code, display_name, status) VALUES (gen_random_uuid(), 'kakuu-status', '架空', 'deleted')"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, status.SqlState);
    }

    [Fact]
    [Trait("Req", "REQ-703-5")]
    public async Task REQ703_5_the_app_login_can_read_but_not_create_or_change_tenants()
    {
        // 医療機関を作る・変える経路は運用者のコマンド（所有者の接続）だけ。実行用の利用者は読み取りだけ。
        await using var app = await new IsolationDb(factory).OpenAppAsync();

        Assert.NotNull(await ScalarAsync(app, "SELECT count(*) FROM tenancy.tenant"));
        foreach (var sql in new[]
                 {
                     "INSERT INTO tenancy.tenant (id, code, display_name, status) VALUES (gen_random_uuid(), 'kakuu-app', '架空', 'active')",
                     "UPDATE tenancy.tenant SET status = 'inactive'",
                     "DELETE FROM tenancy.tenant",
                 })
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(app, sql));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        }
    }

    [Fact]
    [Trait("Req", "REQ-703-5")]
    public async Task REQ703_5_tenants_are_created_and_deactivated_only_by_operator_commands()
    {
        using var client = factory.CreateClient();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:ZeroMigration"] = factory.Database.OwnerConnectionString })
            .Build();
        var code = UniqueCode("kakuu-cmd").Value;

        Assert.Equal(0, await OperatorCommands.TryRunAsync(["--create-tenant", code, "架空第四医療機関"], configuration, Ct));
        Assert.Equal(1, await OperatorCommands.TryRunAsync(["--create-tenant", code, "架空第四医療機関"], configuration, Ct)); // 重複
        Assert.Equal(1, await OperatorCommands.TryRunAsync(["--create-tenant", "架空"], configuration, Ct)); // 値が足りない
        Assert.Equal(0, await OperatorCommands.TryRunAsync(["--deactivate-tenant", code], configuration, Ct));
        Assert.Equal(1, await OperatorCommands.TryRunAsync(["--deactivate-tenant", UniqueCode("kakuu-none").Value], configuration, Ct));
        Assert.Null(await OperatorCommands.TryRunAsync([], configuration, Ct)); // 通常の起動
    }
}
