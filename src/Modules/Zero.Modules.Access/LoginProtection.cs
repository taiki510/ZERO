using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Modules.Tenancy;

namespace Zero.Modules.Access;

/// <summary>
/// ログインの入口の守りの配置の設定（<c>Zero:LoginProtection</c>。docs/specs/authentication.md 12.4・12.7・12.12節）。
/// 医療機関ごとの設定にはしない（医療機関が決まる前に掛けるため）。範囲外なら起動しない。
/// </summary>
internal sealed class LoginProtectionOptions
{
    public const string Section = "Zero:LoginProtection";

    public static readonly (int Min, int Max) PerSourcePermitLimitRange = (5, 1000);
    public static readonly (int Min, int Max) PerLoginIdPermitLimitRange = (3, 1000);
    public static readonly (int Min, int Max) WindowSecondsRange = (10, 3600);
    public static readonly (int Min, int Max) MinimumResponseMillisecondsRange = (100, 2000);

    /// <summary>L1：接続元ごとの、窓の中で受け付けるログインの要求の数（既定 1分に30回）。</summary>
    public int PerSourcePermitLimit { get; set; } = 30;

    public int PerSourceWindowSeconds { get; set; } = 60;

    /// <summary>L2：（医療機関コード、ログインID）ごとの、窓の中で受け付ける数（既定 1分に10回）。</summary>
    public int PerLoginIdPermitLimit { get; set; } = 10;

    public int PerLoginIdWindowSeconds { get; set; } = 60;

    /// <summary>ログインの入口の応答を返すまでの下限（既定 250ms。12.7節の3）。</summary>
    public int MinimumResponseMilliseconds { get; set; } = 250;

    /// <summary>滑る窓の区切りの数（12.4節。設定にしない）。</summary>
    public const int SegmentsPerWindow = 6;

    public TimeSpan PerSourceWindow => TimeSpan.FromSeconds(PerSourceWindowSeconds);

    public TimeSpan PerLoginIdWindow => TimeSpan.FromSeconds(PerLoginIdWindowSeconds);

    public TimeSpan MinimumResponse => TimeSpan.FromMilliseconds(MinimumResponseMilliseconds);

    /// <summary>範囲外の設定の名前（値は出さない）。なければ空。</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        Check(PerSourcePermitLimit, PerSourcePermitLimitRange, nameof(PerSourcePermitLimit));
        Check(PerSourceWindowSeconds, WindowSecondsRange, nameof(PerSourceWindowSeconds));
        Check(PerLoginIdPermitLimit, PerLoginIdPermitLimitRange, nameof(PerLoginIdPermitLimit));
        Check(PerLoginIdWindowSeconds, WindowSecondsRange, nameof(PerLoginIdWindowSeconds));
        Check(MinimumResponseMilliseconds, MinimumResponseMillisecondsRange, nameof(MinimumResponseMilliseconds));
        return problems;

        void Check(int value, (int Min, int Max) range, string name)
        {
            if (value < range.Min || value > range.Max)
            {
                problems.Add($"{Section}:{name} は {range.Min}〜{range.Max} の範囲で指定してください。");
            }
        }
    }

    internal static SlidingWindowRateLimiterOptions Window(int permits, TimeSpan window) => new()
    {
        PermitLimit = permits,
        Window = window,
        SegmentsPerWindow = SegmentsPerWindow,
        QueueLimit = 0, // 待たせない。超えたらすぐ断る
        AutoReplenishment = true,
    };

    /// <summary>滑る窓は待ち時間を返さないので、窓の1区切りの長さを待ち時間の目安にする（12.4節）。</summary>
    internal static TimeSpan SegmentOf(TimeSpan window) => window / SegmentsPerWindow;
}

/// <summary>範囲外の設定で起動を止める（エラーの文には設定の名前と範囲だけを出す）。</summary>
internal sealed class LoginProtectionOptionsValidator : IValidateOptions<LoginProtectionOptions>
{
    public ValidateOptionsResult Validate(string? name, LoginProtectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var problems = options.Problems();
        return problems.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(problems);
    }
}

/// <summary>
/// ログインの入口の守り（#146、ADR-0018、authentication.md 12節）の部品の登録と、L1（接続元ごと）の方針。
/// </summary>
internal static class LoginProtection
{
    /// <summary>L1 の方針の名前。ログインの入口のエンドポイントに付ける方針はこれ1つ（12.10節）。</summary>
    public const string SourcePolicy = "zero.login.source";

    /// <summary>なじみの接続元とみなす期間（12.5節。コードの定数）。</summary>
    public static readonly TimeSpan FamiliarFor = TimeSpan.FromDays(30);

    /// <summary>なじみのない接続元の合計のロックの倍率（12.5節。コードの定数。#161 の判断待ちの仮の方針 (a)）。</summary>
    public const int UnfamiliarMultiplier = 2;

    /// <summary>ログインの入口の本文の上限（12.3節の6）。</summary>
    public const int MaxBodyBytes = 4 * 1024;

    public static IServiceCollection AddLoginProtection(this IServiceCollection services)
    {
        services.AddOptions<LoginProtectionOptions>()
            .BindConfiguration(LoginProtectionOptions.Section)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<LoginProtectionOptions>, LoginProtectionOptionsValidator>();
        services.AddSingleton<LoginIdLimiter>();
        services.AddSingleton<FamiliarSources>();
        // 実時間で数える（DI の TimeProvider は試験で止まった時計に替わる）。
        services.AddSingleton(sp => new MissingLoginRecordLimiter(sp.GetRequiredService<ILogger<MissingLoginRecordLimiter>>(), TimeProvider.System));
        services.AddHostedService<FamiliarSourcesLoader>();
        // 接続元の記録の古い行の片付け（#188、docs/specs/login-source-cleanup.md 4.2節）。
        services.AddOptions<LoginSourceCleanupOptions>().BindConfiguration(LoginSourceCleanupOptions.Section);
        services.AddHostedService<LoginSourceStateCleanup>();
        services.AddRateLimiter(options => options.AddPolicy(SourcePolicy, context =>
        {
            var settings = context.RequestServices.GetRequiredService<IOptions<LoginProtectionOptions>>().Value;
            return RateLimitPartition.GetSlidingWindowLimiter(
                SourceKey.From(context.Connection.RemoteIpAddress),
                _ => LoginProtectionOptions.Window(settings.PerSourcePermitLimit, settings.PerSourceWindow));
        }));
        return services;
    }

    /// <summary>ログインの入口のエンドポイントに、L1 の方針と、断ったときの待ち時間の目安を付ける。</summary>
    public static RouteHandlerBuilder RequireLoginSourceLimit(this RouteHandlerBuilder endpoint, IServiceProvider services)
    {
        var settings = services.GetRequiredService<IOptions<LoginProtectionOptions>>().Value;
        return endpoint.RequireRateLimiting(SourcePolicy)
            .WithMetadata(new RetryAfterHint(LoginProtectionOptions.SegmentOf(settings.PerSourceWindow)));
    }
}

/// <summary>（医療機関コード、ログインID）の組。制限の鍵（12.4節の L2）。形が合わず読めないものは、まとめて1つの鍵。</summary>
internal readonly record struct LoginKey(string Value)
{
    private const string Malformed = "!";

    public static LoginKey From(string? tenantCodeText, string? loginIdText) =>
        TenantCode.TryParse(tenantCodeText, out var tenantCode) && LoginId.TryParse(loginIdText, out var loginId)
            ? Of(tenantCode, loginId)
            : new LoginKey(Malformed);

    // 医療機関コードとログインIDはどちらも「/」を含まない形なので、つないでも取り違えない。
    public static LoginKey Of(TenantCode tenantCode, LoginId loginId) => new($"{tenantCode.Value}/{loginId.Value}");
}

/// <summary>
/// L2：（医療機関コード、ログインID）ごとの回数の制限（12.4節）。実在するかどうかで数え方を変えない。
/// なじみの接続元（<see cref="FamiliarSources"/>）からの要求は数えない。制限の状態は鍵ごとにメモリに持ち、使われなくなった鍵は片付く。
/// </summary>
internal sealed class LoginIdLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<LoginKey> _limiter;
    private readonly FamiliarSources _familiar;

    public LoginIdLimiter(IOptions<LoginProtectionOptions> options, FamiliarSources familiar)
    {
        var settings = options.Value;
        _familiar = familiar;
        RetryAfter = LoginProtectionOptions.SegmentOf(settings.PerLoginIdWindow);
        _limiter = PartitionedRateLimiter.Create<LoginKey, LoginKey>(key =>
            RateLimitPartition.GetSlidingWindowLimiter(key, _ => LoginProtectionOptions.Window(settings.PerLoginIdPermitLimit, settings.PerLoginIdWindow)));
    }

    /// <summary>断ったときの待ち時間の目安。</summary>
    public TimeSpan RetryAfter { get; }

    /// <summary>1回分を数える。上限を超えていれば false（呼ぶ側が 429 にする）。なじみの接続元なら数えずに true。</summary>
    public bool TryAcquire(LoginKey key, SourceKey source)
    {
        if (_familiar.Contains(key, source))
        {
            return true;
        }

        using var lease = _limiter.AttemptAcquire(key);
        return lease.IsAcquired;
    }

    public void Dispose() => _limiter.Dispose();
}

/// <summary>
/// L2 から外す、なじみの接続元の記憶（12.4節）。ログインが成功したら（医療機関コード、ログインID、接続元の鍵）を30日覚える。
/// 上限の件数（10万件）を超えたら、期限の近いもの（古いもの）から捨てる。DBのロックの判定はここではなく DB の last_success_at で決める。
/// 起動時（<see cref="FamiliarSourcesLoader"/>）と管理者のロック解除で、DB から作り直す。
/// </summary>
internal sealed class FamiliarSources(TimeProvider clock)
{
    /// <summary>覚える件数の上限。</summary>
    internal const int Capacity = 100_000;

    private readonly Lock _gate = new();
    private readonly Dictionary<(LoginKey Key, SourceKey Source), DateTimeOffset> _until = [];

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _until.Count;
            }
        }
    }

    public bool Contains(LoginKey key, SourceKey source)
    {
        lock (_gate)
        {
            if (!_until.TryGetValue((key, source), out var until))
            {
                return false;
            }

            if (until > clock.GetUtcNow())
            {
                return true;
            }

            _until.Remove((key, source));
            return false;
        }
    }

    /// <summary>覚える。<paramref name="lastSuccessAt"/> から30日まで。</summary>
    public void Remember(LoginKey key, SourceKey source, DateTimeOffset lastSuccessAt)
    {
        var until = lastSuccessAt + LoginProtection.FamiliarFor;
        if (until <= clock.GetUtcNow())
        {
            return;
        }

        lock (_gate)
        {
            _until[(key, source)] = _until.TryGetValue((key, source), out var known) && known > until ? known : until;
            if (_until.Count > Capacity)
            {
                // まれにしか起きないので、期限の切れたものと期限の近いものを一度にまとめて捨てる（1割）。
                var now = clock.GetUtcNow();
                foreach (var stale in _until.Where(e => e.Value <= now).Select(e => e.Key).ToList())
                {
                    _until.Remove(stale);
                }

                if (_until.Count > Capacity)
                {
                    foreach (var oldest in _until.OrderBy(e => e.Value).Take(_until.Count - (Capacity * 9 / 10)).Select(e => e.Key).ToList())
                    {
                        _until.Remove(oldest);
                    }
                }
            }
        }
    }
}

/// <summary>
/// 存在しないログインIDの失敗の記録の上限（12.8節、F11）。（医療機関、接続元の鍵）ごとに10分に1件まで書く。
/// 書かなかった件数はメモリで数え、10分ごとに医療機関IDと件数だけをログに出す。覚えの上限（1万件）を超えたら、覚えを足さず書かない側に倒し、
/// その件数も分けてログに出す（医療機関ID・接続元・ログインIDは出さない）。時計は実時間（試験の DI の時計は止まっている）。
/// </summary>
internal sealed partial class MissingLoginRecordLimiter(ILogger<MissingLoginRecordLimiter> logger, TimeProvider realClock)
{
    internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    internal const int Capacity = 10_000;

    private readonly TimeProvider _clock = realClock;
    private readonly Lock _gate = new();
    private readonly Dictionary<(TenantId Tenant, SourceKey Source), DateTimeOffset> _lastWritten = [];
    private readonly Dictionary<TenantId, long> _suppressed = [];
    private long _overCapacity;
    private DateTimeOffset _lastFlush = realClock.GetUtcNow();

    /// <summary>この失敗を記録に書いてよいか。書かないときは数えておく。</summary>
    public bool ShouldRecord(TenantId tenant, SourceKey source)
    {
        bool record;
        (TenantId, long)[]? flushSuppressed = null;
        long flushOver = 0;
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            if (_lastWritten.TryGetValue((tenant, source), out var last) && now - last < Interval)
            {
                record = false;
                _suppressed[tenant] = _suppressed.GetValueOrDefault(tenant) + 1;
            }
            else
            {
                if (_lastWritten.Count >= Capacity)
                {
                    foreach (var stale in _lastWritten.Where(e => now - e.Value >= Interval).Select(e => e.Key).ToList())
                    {
                        _lastWritten.Remove(stale);
                    }
                }

                if (_lastWritten.Count >= Capacity && !_lastWritten.ContainsKey((tenant, source)))
                {
                    record = false; // 覚えを足せない：書かない側に倒す（12.8節）
                    _overCapacity++;
                }
                else
                {
                    record = true;
                    _lastWritten[(tenant, source)] = now;
                }
            }

            if (now - _lastFlush >= Interval)
            {
                flushSuppressed = [.. _suppressed.Select(e => (e.Key, e.Value))];
                flushOver = _overCapacity;
                _suppressed.Clear();
                _overCapacity = 0;
                _lastFlush = now;
            }
        }

        foreach (var (tenantId, count) in flushSuppressed ?? [])
        {
            LogSuppressed(logger, tenantId.Value, count);
        }

        if (flushOver > 0)
        {
            LogOverCapacity(logger, flushOver);
        }

        return record;
    }

    [LoggerMessage(EventId = 8311, Level = LogLevel.Information, Message = "存在しないログインIDの失敗を、記録の上限のため記録しませんでした（医療機関 {TenantId}、{Count} 件）。")]
    private static partial void LogSuppressed(ILogger logger, Guid tenantId, long count);

    [LoggerMessage(EventId = 8312, Level = LogLevel.Warning, Message = "存在しないログインIDの失敗を、記録の上限の覚えがいっぱいのため記録しませんでした（{Count} 件）。")]
    private static partial void LogOverCapacity(ILogger logger, long count);
}
