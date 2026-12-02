using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Zero.Kernel.Http;

/// <summary>
/// 認証なしの入口（ログイン・状態確認）にかける上限（#147、docs/specs/tenant-isolation.md 3.2節）。
/// ASP.NET Core 標準の Rate Limiting で、入口ごとに同時に処理する数を限る。上限を超えて待ち行列にも入れない要求は、
/// DBにもパスワードの照合にも進まずに 429 で断る（断った要求は監査にも残らない）。
/// <para>
/// 上限は接続プールの大きさ（接続文字列 <c>ConnectionStrings:Zero</c> の <c>Maximum Pool Size</c>。既定 100）から決める。
/// ログイン・状態確認はそれぞれ同時にプールの4分の1まで（少なくとも1）とし、認証なしの入口が合わせてプールの半分より多くの接続を
/// 持たないようにする。残りの半分は、ログイン済みの要求（セッションの確認を含む）のために空く。
/// </para>
/// <para>
/// 範囲は医療機関・接続元で分けない全体の上限（接続プールはアプリ全体で1つなので）。接続元や利用者ごとの回数の上限（#146）は、
/// 同じ仕組み（<see cref="RateLimiterOptions"/> の方針）を足す形で重ねる。
/// </para>
/// </summary>
public static class AnonymousEntranceLimits
{
    /// <summary>ログインの入口にかける方針の名前。</summary>
    public const string LoginPolicy = "zero.anonymous.login";

    /// <summary>状態確認（<c>GET /api/system/status</c>）にかける方針の名前。Platform は Kernel を参照しないので、同じ値を自分で持つ。</summary>
    public const string SystemStatusPolicy = "zero.anonymous.system-status";

    /// <summary>接続プールの大きさから決めた上限。</summary>
    internal sealed record Budget(int LoginPermits, int LoginQueue, int SystemStatusPermits, int SystemStatusQueue);

    /// <summary>
    /// 接続プールの大きさ <paramref name="maxPoolSize"/> から上限を決める。同時に処理する数は、入口ごとにプールの4分の1（少なくとも1）。
    /// 待ち行列（接続を持たずに順番を待つ）は、ログインは処理する数の4倍（同じ端末から続けて押した・朝に一斉に入る、を断らないため）、
    /// 状態確認は処理する数と同じ。
    /// </summary>
    internal static Budget BudgetFor(int maxPoolSize)
    {
        var share = Math.Max(1, maxPoolSize / 4);
        return new Budget(share, share * 4, share, share);
    }

    /// <summary>方針を登録する（<c>AddZeroKernel</c> から呼ぶ）。ホストは <c>UseRouting</c> の後、認証の前に <c>UseRateLimiter</c> を置く。</summary>
    internal static IServiceCollection AddAnonymousEntranceLimits(this IServiceCollection services, string connectionString)
    {
        var budget = BudgetFor(new NpgsqlConnectionStringBuilder(connectionString).MaxPoolSize);
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddConcurrencyLimiter(LoginPolicy, limiter =>
            {
                limiter.PermitLimit = budget.LoginPermits;
                limiter.QueueLimit = budget.LoginQueue;
                limiter.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
            });
            options.AddConcurrencyLimiter(SystemStatusPolicy, limiter =>
            {
                limiter.PermitLimit = budget.SystemStatusPermits;
                limiter.QueueLimit = budget.SystemStatusQueue;
                limiter.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
            });
        });
        return services;
    }
}
