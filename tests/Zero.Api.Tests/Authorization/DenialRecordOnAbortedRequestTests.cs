using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Zero.Modules.Access;

namespace Zero.Api.Tests.Authorization;

/// <summary>
/// 拒否の記録（REQ-701 の5）は、要求の接続が切れていても残る（PR #125 のコードレビュー 推奨1）。
/// 記録に要求の取り消しの合図（RequestAborted）を渡していると、送ってすぐ接続を切るだけで、記録を残さずに権限を探れる。
/// 試験では、拒否を記録する部品に渡る直前に、要求を「取り消し済み」にして確かめる。
/// </summary>
public sealed class DenialRecordOnAbortedRequestTests : AuthzTestBase
{
    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IAuthorizationMiddlewareResultHandler>();
            services.AddSingleton<IAuthorizationMiddlewareResultHandler>(sp => new AbortBeforeHandling(ActivatorUtilities.CreateInstance<OperationDenialRecorder>(sp)));
        });
    }

    [Fact]
    [Trait("Req", "REQ-701-5")]
    public async Task REQ701_5_a_refused_operation_is_recorded_even_when_the_request_was_aborted()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (dietitian, _) = await LoggedInAsync(tenant, "test-dietitian-01", Role.Dietitian);

        try
        {
            using var response = await CallAsync(dietitian, "order.confirm");
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            // 取り消し済みの要求への応答が返らなくてもよい。確かめたいのは記録が残ったことだけ。
        }

        var denial = Assert.Single(await ReadDeniedRecordsAsync(tenant));
        Assert.Equal("order.confirm", denial.Operation);
        Assert.Equal("test-dietitian-01", denial.Actor);
        Assert.DoesNotContain("order.confirm", ProbeHits);
    }

    private sealed class AbortBeforeHandling(IAuthorizationMiddlewareResultHandler inner) : IAuthorizationMiddlewareResultHandler
    {
        public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
        {
            if (authorizeResult.Forbidden)
            {
                context.RequestAborted = new CancellationToken(canceled: true); // 拒む要求だけ。ログインなどほかの要求は普段どおり
            }

            return inner.HandleAsync(next, context, policy, authorizeResult);
        }
    }
}
