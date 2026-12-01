using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel;

namespace Zero.Api.Tests.Acceptance;

/// <summary>Issue #105 の受入条件4（AddZeroKernel の拒否）と5（テストの準備がロールを書き換えない）。DBにはつながない。</summary>
public sealed class Issue105KernelAndTestSetupAcceptanceTests
{
    private const string Base = "Host=localhost;Database=zero_probe;Username=zero_app_login;Password=x";

    private static void Register(string connectionString) =>
        new ServiceCollection().AddZeroKernel(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Zero"] = connectionString }).Build());

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-4")]
    [InlineData(Base + ";Multiplexing=true")]
    [InlineData(Base + ";No Reset On Close=true")]
    [InlineData(Base + ";NoResetOnClose=true")]
    [InlineData(Base + ";Options=-c zero.tenant_id=a0000000-0000-4000-8000-00000000000a")]
    [InlineData(Base + ";Options=-c Zero.Tenant_ID=a0000000-0000-4000-8000-00000000000a")]
    [InlineData(Base + ";Options='-c application_name=x -c zero.tenant_id=a0000000-0000-4000-8000-00000000000a'")]
    public void AC4_add_zero_kernel_rejects_unsafe_connection_strings(string connectionString) =>
        Assert.ThrowsAny<Exception>(() => Register(connectionString));

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-4")]
    [InlineData(Base)]
    [InlineData(Base + ";No Reset On Close=false;Multiplexing=false")]
    [InlineData(Base + ";Options=-c statement_timeout=5000")]
    public void AC4_add_zero_kernel_accepts_safe_connection_strings(string connectionString) => Register(connectionString);

    // 受入条件5：接続先が localhost・127.0.0.1・CI のサービス名（postgres）でなく、許可の環境変数もなければ、何もせずに止まる。
    // 接続しない（到達できないホストを指す）ので、止まる前にロールを書き換えられないことも分かる。

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-5")]
    [InlineData("Host=db.zero-test.invalid;Username=zero", null)]
    [InlineData("Host=10.255.255.1;Username=zero", null)]
    [InlineData("Host=db.zero-test.invalid;Username=zero", "")]
    [InlineData("Host=db.zero-test.invalid;Username=zero", "0")]
    [InlineData("Host=db.zero-test.invalid;Username=zero", "true")]
    [InlineData("Host=localhost,db.zero-test.invalid;Username=zero", null)]
    [InlineData("Host=localhost.zero-test.invalid;Username=zero", null)]
    public void AC5_test_setup_refuses_an_unknown_server_without_the_explicit_permission(string server, string? allow) =>
        Assert.Throws<InvalidOperationException>(() => TestDatabase.EnsureServerMayHaveItsRolesChanged(server, allow));

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [Trait("AC", "105-5")]
    [InlineData("Host=localhost;Port=55432;Username=zero", null)]
    [InlineData("Host=127.0.0.1;Username=zero", null)]
    [InlineData("Host=postgres;Username=zero", null)]
    [InlineData("Host=db.zero-test.invalid;Username=zero", "1")]
    public void AC5_test_setup_accepts_the_development_ci_servers_and_the_explicit_permission(string server, string? allow) =>
        TestDatabase.EnsureServerMayHaveItsRolesChanged(server, allow);
}
