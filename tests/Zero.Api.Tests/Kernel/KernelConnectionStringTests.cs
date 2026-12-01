using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel;

namespace Zero.Api.Tests.Kernel;

/// <summary>
/// AddZeroKernel が、実行用の接続文字列を使い方を限る構成（docs/specs/tenant-isolation.md 3.2節）に照らすこと（#105。
/// PR #104 コードレビュー推奨2、セキュリティレビュー推奨1）。DBにはつながない。
/// </summary>
public sealed class KernelConnectionStringTests
{
    private const string Base = "Host=localhost;Database=zero_probe;Username=zero_app_login";

    private static void Register(string connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Zero"] = connectionString })
            .Build();
        new ServiceCollection().AddZeroKernel(configuration);
    }

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [InlineData(Base + ";Multiplexing=true")]
    [InlineData(Base + ";No Reset On Close=true")]
    [InlineData(Base + ";Options=-c zero.tenant_id=a0000000-0000-4000-8000-00000000000a")]
    [InlineData(Base + ";Options='-c search_path=platform -c zero.tenant_id=a0000000-0000-4000-8000-00000000000a'")]
    [InlineData(Base + ";Options=-c ZERO.Tenant_Id=a0000000-0000-4000-8000-00000000000a")] // 設定の名前は大文字と小文字を区別しない
    [InlineData(Base + ";Options=--zero.tenant_id=a0000000-0000-4000-8000-00000000000a")]
    [InlineData(Base + ";Options=-c zero.tenant-id=a0000000-0000-4000-8000-00000000000a")] // 設定の名前のハイフンは下線に読み替えられる
    [InlineData(Base + ";Options=--zero.tenant-id=a0000000-0000-4000-8000-00000000000a")]
    [InlineData(Base + @";Options=-c zero.tenant\_id=a0000000-0000-4000-8000-00000000000a")] // バックスラッシュは次の1文字をそのまま使う印
    public void NFR015_2_add_zero_kernel_rejects_connection_strings_that_can_leak_a_tenant_between_requests(string connectionString)
    {
        Assert.Throws<InvalidOperationException>(() => Register(connectionString));
    }

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [InlineData(Base)]
    [InlineData(Base + ";Multiplexing=false;No Reset On Close=false")]
    [InlineData(Base + ";Options=-c statement_timeout=5000")]
    public void NFR015_2_add_zero_kernel_accepts_the_restricted_configuration(string connectionString)
    {
        Register(connectionString);
    }
}
