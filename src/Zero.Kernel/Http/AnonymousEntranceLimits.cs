using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
/// ログインの照合の上限は、エンドポイントの方針ではなく <see cref="LoginVerificationGate"/> としてログインの入口のハンドラーが取る
/// （#146、docs/specs/authentication.md 12.10節）。ASP.NET Core の Rate Limiting はエンドポイントに付いた方針を1つしか使わないので、
/// ログインの入口のエンドポイントには接続元ごとの回数の制限（Access の方針）だけを付け、照合の上限はその後ろ（ハンドラーの中）で、
/// 照合とその前後のトランザクションの間だけ持つ。
/// </para>
/// </summary>
public static class AnonymousEntranceLimits
{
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

    /// <summary>
    /// 方針と照合の上限を登録する（<c>AddZeroKernel</c> から呼ぶ）。ホストは <c>UseRouting</c> の後、認証の前に <c>UseRateLimiter</c> を置く。
    /// 断ったときの応答（本文と <c>Retry-After</c>）は、どの方針でも <see cref="TooManyRequests"/> で書く（#146）。
    /// </summary>
    internal static IServiceCollection AddAnonymousEntranceLimits(this IServiceCollection services, string connectionString)
    {
        var budget = BudgetFor(new NpgsqlConnectionStringBuilder(connectionString).MaxPoolSize);
        services.AddSingleton(new LoginVerificationGate(budget.LoginPermits, budget.LoginQueue));
        services.AddSingleton<RateLimitRejectionLog>();
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, cancellationToken) =>
            {
                var http = context.HttpContext;
                var policy = http.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName ?? "global";
                http.RequestServices.GetRequiredService<RateLimitRejectionLog>().Count(policy);
                var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var hinted)
                    ? hinted
                    : http.GetEndpoint()?.Metadata.GetMetadata<RetryAfterHint>()?.Value ?? TooManyRequests.ConcurrencyRetryAfter;
                await TooManyRequests.WriteAsync(http, retryAfter, cancellationToken);
            };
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

/// <summary>
/// ログインの照合の同時実行数の上限（#147 の上限。#146 でエンドポイントの方針からハンドラーの中に移した。authentication.md 12.3節の9・14）。
/// 空きがなければ接続を持たずに待ち行列で待ち、待ち行列もいっぱいなら取れない（呼ぶ側が 429 にする）。
/// 医療機関・接続元で分けない全体の上限なので、接続元ごと・（医療機関、ログインID）ごとの上限を通った要求だけが取りに来る。
/// </summary>
public sealed class LoginVerificationGate : IDisposable
{
    private readonly ConcurrencyLimiter _limiter;

    internal LoginVerificationGate(int permits, int queue)
    {
        PermitLimit = permits;
        _limiter = new ConcurrencyLimiter(new ConcurrencyLimiterOptions
        {
            PermitLimit = permits,
            QueueLimit = queue,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        });
    }

    /// <summary>同時に照合できる数。</summary>
    public int PermitLimit { get; }

    /// <summary>枠を取る。取れなかったときは <see cref="RateLimitLease.IsAcquired"/> が false。取れた枠は必ず破棄して返す。</summary>
    public ValueTask<RateLimitLease> AcquireAsync(CancellationToken cancellationToken) => _limiter.AcquireAsync(1, cancellationToken);

    /// <summary>枠の今の空きと、これまでに渡した数。試験が、枠が返った時点を時間の見込みによらず知るためのもの（#714）。</summary>
    internal RateLimiterStatistics Statistics() => _limiter.GetStatistics()!;

    public void Dispose() => _limiter.Dispose();
}

/// <summary>
/// エンドポイントの方針で断ったときに返す待ち時間の目安（制限の部品が待ち時間を返さないとき。#146 の滑る窓は返さない）。
/// エンドポイントの目印として付ける。
/// </summary>
public sealed class RetryAfterHint(TimeSpan value)
{
    public TimeSpan Value { get; } = value;
}

/// <summary>
/// 回数・同時実行数の上限に当たったときの応答（#146、authentication.md 12.4節「429 の応答」）。どの上限で断ったかによらず、
/// 同じ本文と <c>Retry-After</c>（秒、1以上の整数。小数は切り上げ）を返す。どの上限に当たったかは出さない。
/// </summary>
public static class TooManyRequests
{
    /// <summary>同時実行数の上限で断ったときの待ち時間（待ち行列があふれるのは一時的な山なので短い）。</summary>
    public static readonly TimeSpan ConcurrencyRetryAfter = TimeSpan.FromSeconds(1);

    /// <summary><c>Retry-After</c> の秒数。1以上の整数で、小数は切り上げる。</summary>
    public static int Seconds(TimeSpan retryAfter) => Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));

    /// <summary>ミドルウェア（<see cref="RateLimiterOptions.OnRejected"/>）から書く。</summary>
    public static async Task WriteAsync(HttpContext context, TimeSpan retryAfter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = Seconds(retryAfter).ToString(CultureInfo.InvariantCulture);
        await context.Response.WriteAsJsonAsync(Body, options: null, contentType: "application/problem+json", cancellationToken: cancellationToken);
    }

    /// <summary>ハンドラーの中で断るときの結果。</summary>
    public static IResult Result(TimeSpan retryAfter) => new TooManyRequestsResult(retryAfter);

    private static readonly object Body = new
    {
        type = ProblemTypes.TooManyRequests,
        title = "しばらく待ってから試してください",
        status = StatusCodes.Status429TooManyRequests,
    };

    private sealed class TooManyRequestsResult(TimeSpan retryAfter) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) => WriteAsync(httpContext, retryAfter, httpContext.RequestAborted);
    }
}

/// <summary>
/// 上限で断った件数を、方針ごとに1分に1回までログに出す（authentication.md 12.4節「ログ」）。接続元・医療機関コード・ログインIDは出さない。
/// </summary>
public sealed partial class RateLimitRejectionLog(ILogger<RateLimitRejectionLog> logger)
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private readonly TimeProvider _clock = TimeProvider.System; // 実時間（DI の時計は試験で止まっている）
    private readonly Lock _gate = new();
    private readonly Dictionary<string, long> _counts = new(StringComparer.Ordinal);
    private DateTimeOffset _lastFlush = DateTimeOffset.MinValue;

    /// <summary>断った1件を数える。前に出してから1分たっていれば、たまった件数を出す。<paramref name="policy"/> は方針の名前（固定の文字列）。</summary>
    public void Count(string policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        KeyValuePair<string, long>[]? flush = null;
        lock (_gate)
        {
            _counts[policy] = _counts.GetValueOrDefault(policy) + 1;
            var now = _clock.GetUtcNow();
            if (now - _lastFlush >= Interval)
            {
                flush = [.. _counts];
                _counts.Clear();
                _lastFlush = now;
            }
        }

        foreach (var (name, count) in flush ?? [])
        {
            LogRejected(logger, name, count);
        }
    }

    [LoggerMessage(EventId = 8401, Level = LogLevel.Warning, Message = "認証なしの入口の上限で要求を断りました（方針 {Policy}、{Count} 件）。")]
    private static partial void LogRejected(ILogger logger, string policy, long count);
}
