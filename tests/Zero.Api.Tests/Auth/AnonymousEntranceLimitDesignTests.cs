using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Api.Tests.TenantIsolation;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Modules.Platform;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// #147 の実装の形を確かめる補助の試験（受入試験は qa が書いた <see cref="UnauthenticatedConnectionBudgetTests"/>）。
/// 上限の決め方、入口に付けた方針の名前、作業の単位がトランザクションの外で接続を持たないこと。
/// </summary>
public sealed class AnonymousEntranceLimitDesignTests : AuthTestBase
{
    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(100)]
    [Trait("Req", "NFR-001-3")]
    [Trait("Issue", "147-AC3")]
    public void AC3_anonymous_entrances_together_may_hold_at_most_half_of_the_connection_pool(int maxPoolSize)
    {
        var budget = AnonymousEntranceLimits.BudgetFor(maxPoolSize);

        Assert.True(budget.LoginPermits >= 1 && budget.SystemStatusPermits >= 1);
        Assert.True(budget.LoginPermits + budget.SystemStatusPermits <= maxPoolSize / 2,
            $"プール {maxPoolSize} に対して、ログイン {budget.LoginPermits}・状態確認 {budget.SystemStatusPermits}");    }

    [Fact]
    [Trait("Req", "NFR-001-3")]
    [Trait("Issue", "147-AC3")]
    public void AC3_the_login_and_status_entrances_carry_the_policies_that_the_kernel_registers()
    {
        // Platform は Kernel を参照しないので、方針の名前を自分で持つ。名前がずれると、要求のたびに例外になる（ここで先に気づく）。
        // #146 で、ログインの入口のエンドポイントの方針は接続元ごとの制限（L1）の1つにし、#147 の照合の上限はハンドラーの中で取るようにした
        // （ASP.NET Core はエンドポイントの方針を1つしか使わないため。authentication.md 12.10節）。照合の上限が効いていることは
        // LoginEntranceProtectionTests.Issue146_1_the_source_limit_and_the_verification_limit_both_work_* が確かめる。
        Assert.Equal(AnonymousEntranceLimits.SystemStatusPolicy, PlatformModule.SystemStatusRateLimitPolicy);
        _ = NewBrowser();
        var endpoints = Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

        Assert.Equal(Zero.Modules.Access.LoginProtection.SourcePolicy, PolicyOf(endpoints, HttpMethods.Post, "/api/auth/login"));
        Assert.Equal(AnonymousEntranceLimits.SystemStatusPolicy, PolicyOf(endpoints, HttpMethods.Get, "/api/system/status"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Req", "NFR-005-1")]
    [Trait("Issue", "147-AC1")]
    public async Task AC1_the_unit_of_work_returns_its_connection_to_the_pool_when_the_transaction_ends(bool commit)
    {
        // プールの大きさ1。作業の単位がトランザクションを終えた後も接続を持ったままなら、同じ範囲が生きている間は別の範囲が接続を取れない。
        var builder = new NpgsqlConnectionStringBuilder(Root.Database.ConnectionString) { MaxPoolSize = 1, Timeout = 3 };
        await using var services = KernelProbe.CreateServices(builder.ConnectionString);

        await using var first = services.CreateAsyncScope();
        var firstWork = first.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await firstWork.BeginAsync(Ct);
        if (commit)
            await firstWork.CommitAsync(Ct);
        else
            await firstWork.RollbackAsync(Ct);

        await using var second = services.CreateAsyncScope();
        var secondWork = second.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await secondWork.BeginAsync(Ct); // 1本目を返していなければ、ここで待ちの上限を過ぎて例外になる
        await secondWork.RollbackAsync(Ct);

        await firstWork.BeginAsync(Ct); // 返した後も、同じ作業の単位でまた始められる
        await firstWork.RollbackAsync(Ct);
    }

    private static string? PolicyOf(IEnumerable<RouteEndpoint> endpoints, string method, string path)
    {
        var endpoint = endpoints.Single(e =>
            string.Equals("/" + e.RoutePattern.RawText?.TrimStart('/'), path, StringComparison.OrdinalIgnoreCase)
            && e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains(method) == true);
        return endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;
    }
}
