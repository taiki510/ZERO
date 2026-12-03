using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Primitives;
using IPNetwork = System.Net.IPNetwork;

namespace Zero.Api;

/// <summary>
/// 中継機（逆向きプロキシ）の後ろに置いたときの接続元の決め方（ADR-0018 の決定1、docs/specs/authentication.md 12.2節）。
/// <list type="bullet">
/// <item>配置の設定 <c>Zero:ReverseProxy:TrustedProxies</c>（アドレス）・<c>TrustedNetworks</c>（範囲）に挙げた相手から届いた要求に限り、
/// <c>X-Forwarded-For</c> と <c>X-Forwarded-Proto</c> を処理する。<c>X-Forwarded-Host</c> は処理しない。</item>
/// <item>どちらも空（既定）なら、ヘッダーを読まない（ForwardedHeadersMiddleware を登録しない）。設定があっても、ASP.NET Core の既定の
/// 「ループバックを信用する」は消して、設定の一覧だけにする。</item>
/// <item>読む段数は <c>ForwardLimit</c>（既定1、1〜3）。右端からその段数だけを使う。</item>
/// <item>IPv4 を写した IPv6（<c>::ffff:a.b.c.d</c>）で届いた接続元は、ほかの処理の前に IPv4 に直す。IPv4 の中継機は IPv4 の形で、IPv6 の中継機は
/// IPv6 の形で照らす（#183）。</item>
/// <item>読めない値、IPv4 で /16 より広い範囲・IPv6 で /48 より広い範囲、IPv4 を写した IPv6 の範囲（<c>::ffff:0:0/96</c>）に重なる範囲、
/// 範囲外の段数は、起動を止める（エラーの文には設定の名前だけを出す）。</item>
/// <item>信用しない相手から <c>X-Forwarded-For</c> が届いた件数と、信用する中継機から届いたのに読めない件数を、1分に1回まで警告のログに出す
/// （アドレス・ヘッダーの値は出さない）。中継機の設定の忘れに運用者が気づけるように、設定がなくても数える。</item>
/// </list>
/// </summary>
internal sealed partial class ReverseProxy
{
    public const string Section = "Zero:ReverseProxy";

    private static readonly (int Min, int Max) ForwardLimitRange = (1, 3);

    private ReverseProxy(IReadOnlyList<IPAddress> proxies, IReadOnlyList<IPNetwork> networks, int forwardLimit)
    {
        Proxies = proxies;
        Networks = networks;
        ForwardLimit = forwardLimit;
    }

    public IReadOnlyList<IPAddress> Proxies { get; }

    public IReadOnlyList<IPNetwork> Networks { get; }

    public int ForwardLimit { get; }

    public bool Enabled => Proxies.Count > 0 || Networks.Count > 0;

    /// <summary>設定を読んで確かめる。合わなければ <see cref="InvalidOperationException"/>（起動を止める）。</summary>
    public static ReverseProxy Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(Section);

        var proxies = new List<IPAddress>();
        foreach (var text in Values(section.GetSection("TrustedProxies")))
        {
            if (!IPAddress.TryParse(text, out var address))
            {
                throw Invalid("TrustedProxies", "アドレスとして読めない値があります");
            }

            // 接続元は IPv4 の形に直してから照らす（UseZeroForwardedHeaders）ので、一覧も同じ形にそろえる。1つのアドレスなので広がらない。
            proxies.Add(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);
        }

        var networks = new List<IPNetwork>();
        foreach (var text in Values(section.GetSection("TrustedNetworks")))
        {
            if (!IPNetwork.TryParse(text, out var network))
            {
                throw Invalid("TrustedNetworks", "範囲として読めない値があります（192.0.2.0/24 の形）");
            }

            if (OverlapsIPv4Mapped(network))
            {
                throw Invalid("TrustedNetworks", "IPv4 を写した IPv6 の範囲（::ffff: で始まる形）に重なる範囲は指定できません。IPv4 の範囲は 192.0.2.0/24 の形で書いてください");
            }

            var tooWide = network.BaseAddress.AddressFamily == AddressFamily.InterNetwork ? network.PrefixLength < 16 : network.PrefixLength < 48;
            if (tooWide)
            {
                throw Invalid("TrustedNetworks", "IPv4 で /16、IPv6 で /48 より広い範囲は指定できません");
            }

            networks.Add(network);
        }

        var limitText = section["ForwardLimit"];
        var limit = 1;
        if (!string.IsNullOrWhiteSpace(limitText)
            && (!int.TryParse(limitText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out limit)
                || limit < ForwardLimitRange.Min || limit > ForwardLimitRange.Max))
        {
            throw Invalid("ForwardLimit", $"{ForwardLimitRange.Min}〜{ForwardLimitRange.Max} で指定してください");
        }

        return new ReverseProxy(proxies, networks, limit);
    }

    /// <summary>信用する中継機から届いた要求か。</summary>
    public bool IsTrusted(IPAddress? remote)
    {
        if (remote is null)
        {
            return false;
        }

        var address = remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote;
        return Proxies.Any(p => p.Equals(address) || p.Equals(remote)) || Networks.Any(n => n.Contains(address));
    }

    /// <summary>ForwardedHeadersMiddleware の設定。ループバックを信用する既定は消す。</summary>
    public ForwardedHeadersOptions Options()
    {
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = ForwardLimit,
            RequireHeaderSymmetry = false,
        };
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var proxy in Proxies)
        {
            options.KnownProxies.Add(proxy);
        }

        foreach (var network in Networks)
        {
            options.KnownIPNetworks.Add(network);
        }

        return options;
    }

    /// <summary>
    /// IPv4 を写した IPv6 の範囲（<c>::ffff:0:0/96</c>）に重なるか（#183）。接続元は IPv4 の形に直してから照らす
    /// （<see cref="ReverseProxyExtensions.UseZeroForwardedHeaders"/>）ので、<c>::ffff:192.0.2.0/120</c> や <c>::/80</c> のような範囲は
    /// どの IPv4 の接続元にも当たらず、運用者が IPv4 の中継機のつもりで書いても効かない。効かない設定に気づけるよう、広さによらず起動を止め、
    /// IPv4 の形（<c>192.0.2.0/24</c>）で書かせる。直す処理が外れたときに IPv4 の全体を信用させる書き方を、あらかじめ塞ぐ意味もある。
    /// </summary>
    /// <remarks>
    /// 2つの範囲が重なるのは、短い方の接頭辞の長さまでのビットが一致するとき。<see cref="IPNetwork.Contains"/> は IPv4 を写したアドレスを
    /// 特別に扱いうるので使わず、アドレスのバイトで比べる。
    /// </remarks>
    private static bool OverlapsIPv4Mapped(IPNetwork network)
    {
        if (network.BaseAddress.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return false;
        }

        const int MappedPrefixLength = 96;
        Span<byte> mapped = stackalloc byte[16];
        mapped[10] = 0xff;
        mapped[11] = 0xff;
        var bytes = network.BaseAddress.GetAddressBytes();
        var bits = Math.Min(network.PrefixLength, MappedPrefixLength);
        for (var i = 0; i < bits; i++)
        {
            var mask = (byte)(0x80 >> (i % 8));
            if ((bytes[i / 8] & mask) != (mapped[i / 8] & mask))
            {
                return false;
            }
        }

        return true;
    }

    private static IEnumerable<string> Values(IConfigurationSection section)
    {
        // 配列（:0, :1, …）でも、カンマ区切りの1つの値でもよい（環境変数で渡しやすいように）。
        var items = section.GetChildren().Select(c => c.Value).Where(v => v is not null).Cast<string>().ToList();
        if (items.Count == 0 && section.Value is { } single)
        {
            items = [.. single.Split(',')];
        }

        return items.Select(v => v.Trim()).Where(v => v.Length > 0);
    }

    private static InvalidOperationException Invalid(string name, string reason) =>
        new($"{Section}:{name} の設定が正しくありません（{reason}）。docs/specs/authentication.md 12.2節。");
}

/// <summary>
/// 中継のヘッダーの扱いの見張り（authentication.md 12.2節。臨床安全レビュー必須2）。ForwardedHeadersMiddleware より前に置く。
/// 信用しない相手から <c>X-Forwarded-For</c> が届いた件数（中継機の設定の忘れ）と、信用する中継機から届いたのに <c>X-Forwarded-For</c> が
/// ない・読めない件数（全員が1つの接続元にまとまる）を数え、それぞれ1分に1回まで件数だけを警告のログに出す。
/// </summary>
internal sealed partial class ForwardedHeaderWatch(ReverseProxy proxy, ILogger<ForwardedHeaderWatch> logger)
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private readonly Lock _gate = new();
    private readonly TimeProvider _clock = TimeProvider.System;
    private long _untrusted;
    private long _unreadable;
    private DateTimeOffset _lastUntrusted = DateTimeOffset.MinValue;
    private DateTimeOffset _lastUnreadable = DateTimeOffset.MinValue;

    public Task InvokeAsync(HttpContext context, Func<Task> next)
    {
        var hasHeader = context.Request.Headers.TryGetValue(ForwardedHeadersDefaults.XForwardedForHeaderName, out var values);
        if (proxy.IsTrusted(context.Connection.RemoteIpAddress))
        {
            if (!hasHeader || !Readable(values.ToString()))
            {
                Count(ref _unreadable, ref _lastUnreadable, static (l, n) => LogUnreadable(l, n));
            }
        }
        else if (hasHeader)
        {
            Count(ref _untrusted, ref _lastUntrusted, static (l, n) => LogUntrusted(l, n));
        }

        return next();
    }

    private static bool Readable(string header)
    {
        var last = header.Split(',').Select(v => v.Trim()).LastOrDefault(v => v.Length > 0);
        return last is not null && (IPAddress.TryParse(last, out _) || IPEndPoint.TryParse(last, out _));
    }

    private void Count(ref long counter, ref DateTimeOffset last, Action<ILogger, long> log)
    {
        long flush = 0;
        lock (_gate)
        {
            counter++;
            var now = _clock.GetUtcNow();
            if (now - last >= Interval)
            {
                flush = counter;
                counter = 0;
                last = now;
            }
        }

        if (flush > 0)
        {
            log(logger, flush);
        }
    }

    [LoggerMessage(EventId = 8411, Level = LogLevel.Warning, Message = "信用する中継機の一覧（Zero:ReverseProxy）にない相手から X-Forwarded-For が届きました（{Count} 件。ヘッダーは無視しました）。中継機の後ろに置いているなら、設定を確かめてください。")]
    private static partial void LogUntrusted(ILogger logger, long count);

    [LoggerMessage(EventId = 8412, Level = LogLevel.Warning, Message = "信用する中継機から、X-Forwarded-For がない・読めない要求が届きました（{Count} 件。接続元は中継機のアドレスのまま）。中継機の設定を確かめてください。")]
    private static partial void LogUnreadable(ILogger logger, long count);
}

internal static class ReverseProxyExtensions
{
    /// <summary>ほかのどのミドルウェアよりも前に置く（12.2節）。</summary>
    /// <remarks>
    /// 最初に、IPv4 を写した IPv6（<c>::ffff:a.b.c.d</c>）で届いた接続元を IPv4 に直す（#183。PR #190 のセキュリティレビュー必須1）。
    /// 本番のコンテナは IPv6 の両対応で待ち受ける（<c>ASPNETCORE_HTTP_PORTS</c>）ので、IPv4 の接続元はこの形で届く。
    /// ForwardedHeadersMiddleware が使う <see cref="System.Net.IPNetwork.Contains"/> は、接頭辞が96より長い IPv6 の範囲にこの形のアドレスを
    /// 渡すと下位32ビットだけで照らすため、直さないと <c>2001:db8::/97</c> のような普通の IPv6 の範囲が IPv4 の利用者を中継機として信用させる。
    /// IPv4 に直せば、IPv6 の範囲は IPv4 のアドレスを含まない（アドレスの種類が違えば含まない）ので、範囲の書き方によらずこの抜け道が閉じる。
    /// 設定がないときも直す（制限とロックの鍵・監査・セッションの記録の接続元を同じ形にそろえる）。
    /// 中継機の設定があるときは、<c>X-Forwarded-For</c> の中の写した形も IPv4 に直す。<c>ForwardLimit</c> が2以上だと、ミドルウェアは
    /// ヘッダーの中のアドレス（中継機が書いた利用者のアドレス）も範囲で照らすので、そこでも同じ抜け道が開くため。
    /// </remarks>
    public static IApplicationBuilder UseZeroForwardedHeaders(this IApplicationBuilder app, ReverseProxy proxy)
    {
        app.Use((context, next) =>
        {
            if (context.Connection.RemoteIpAddress is { IsIPv4MappedToIPv6: true } mapped)
            {
                context.Connection.RemoteIpAddress = mapped.MapToIPv4();
            }

            if (proxy.Enabled
                && context.Request.Headers.TryGetValue(ForwardedHeadersDefaults.XForwardedForHeaderName, out var values)
                && ToIPv4Form(values) is { } rewritten)
            {
                context.Request.Headers[ForwardedHeadersDefaults.XForwardedForHeaderName] = rewritten;
            }

            return next(context);
        });
        var watch = new ForwardedHeaderWatch(proxy, app.ApplicationServices.GetRequiredService<ILogger<ForwardedHeaderWatch>>());
        app.Use(watch.InvokeAsync);
        if (proxy.Enabled)
        {
            app.UseForwardedHeaders(proxy.Options());
        }

        return app;
    }

    /// <summary>
    /// <c>X-Forwarded-For</c> の値のうち、IPv4 を写した IPv6（<c>::ffff:a.b.c.d</c>、ポートつきの <c>[::ffff:a.b.c.d]:n</c>）を IPv4 の形に直す。
    /// 直すものがなければ null（ヘッダーに触らない）。読めない値はそのまま残す（扱いはミドルウェアに任せる）。
    /// </summary>
    private static string? ToIPv4Form(StringValues values)
    {
        var changed = false;
        var items = new List<string>();
        foreach (var value in values)
        {
            foreach (var part in (value ?? string.Empty).Split(','))
            {
                var text = part.Trim();
                if (IPAddress.TryParse(text, out var address) && address.IsIPv4MappedToIPv6)
                {
                    text = address.MapToIPv4().ToString();
                    changed = true;
                }
                else if (IPEndPoint.TryParse(text, out var endPoint) && endPoint.Address.IsIPv4MappedToIPv6)
                {
                    text = new IPEndPoint(endPoint.Address.MapToIPv4(), endPoint.Port).ToString();
                    changed = true;
                }

                items.Add(text);
            }
        }

        return changed ? string.Join(", ", items) : null;
    }
}
