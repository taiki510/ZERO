using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// 本番のコンテナと同じ IPv6 の両対応の待ち受け（<c>ASPNETCORE_HTTP_PORTS=8080</c> は <c>http://*:8080</c> と同じで、Kestrel は <c>[::]</c> で
/// IPv4 も受ける）に、実際の <see cref="ReverseProxyExtensions.UseZeroForwardedHeaders"/>（ForwardedHeadersMiddleware を含む）を置き、
/// IPv4（127.0.0.1）で本物の TCP の接続を当てる（#183。PR #190 のセキュリティレビュー必須1）。
/// <para>
/// IPv4 の接続元は <c>::ffff:127.0.0.1</c> で届く。<see cref="System.Net.IPNetwork.Contains"/> は、接頭辞が96より長い IPv6 の範囲に
/// この形のアドレスを渡すと下位32ビットだけで照らすので、<c>2001:db8::/97</c> のような普通の IPv6 の範囲が IPv4 の利用者を中継機として
/// 信用させうる。設定の値の確かめだけの試験ではこの食い違いは見えないので、待ち受けから通して確かめる。DB は使わない。
/// </para>
/// <para>
/// IPv6 が要る。クラウドのセッション（Anthropic のクラウドで動く Claude Code。環境変数 <c>CLAUDE_CODE_REMOTE=true</c>）の仮想マシンには
/// IPv6 がないので、そこで IPv6 の自分宛ての接続ができないときだけ飛ばす（#681）。CI と自律開発の仮想マシンでは今までどおり流れ、
/// IPv6 がなければ前提の確かめで落ちる（黙って飛ばさない）。
/// </para>
/// </summary>
public sealed class ForwardedHeaderDualModeTests
{
    private const string Forged = "198.51.100.7";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>127.0.0.1 を 32 ビットの数で表すと 0x7f000001。下位32ビットがこれに合う IPv6 の範囲を並べる。</summary>
    [Theory]
    [InlineData("2001:db8::/97")] // 下位32ビットの最上位のビットが0の IPv4（全体の半分）に当たる
    [InlineData("2001:db8::7f00:0/104")] // 127.0.0.0/8 に当たる
    [InlineData("2001:db8::7f00:1/128")] // 127.0.0.1 だけに当たる
    [InlineData("fd00::7f00:0/112")]
    [InlineData("::7f00:1/128")]
    [Trait("Req", "REQ-ACCESS-146-1")]
    [Trait("Issue", "183-AC1")]
    public async Task Issue183_1_on_a_dual_mode_listener_an_ipv6_range_does_not_make_an_ipv4_client_a_trusted_proxy(string network)
    {
        var seen = await SendAsync(new() { ["Zero:ReverseProxy:TrustedNetworks:0"] = network }, IPAddress.Loopback);

        Assert.True(seen.Original == "::ffff:127.0.0.1", $"前提：待ち受けが IPv6 の両対応でないと、この試験は意味がない（IPv6 が使える環境が要る）。届いた形：{seen.Original}"); // 両対応の待ち受けで、IPv4 の接続が写した形で届いたこと（前提）
        Assert.Equal("127.0.0.1", seen.Source); // X-Forwarded-For は使われない
    }

    /// <summary>対照：IPv4 の形で書いた中継機・範囲は、両対応の待ち受けでも IPv4 の接続を信用する（守りを直して中継機の後ろで使えなくなっていない）。</summary>
    [Theory]
    [InlineData("Zero:ReverseProxy:TrustedProxies:0", "127.0.0.1")]
    [InlineData("Zero:ReverseProxy:TrustedProxies:0", "::ffff:127.0.0.1")]
    [InlineData("Zero:ReverseProxy:TrustedNetworks:0", "127.0.0.0/16")]
    [Trait("Req", "REQ-ACCESS-146-1")]
    [Trait("Issue", "183-AC1")]
    public async Task Issue183_1_on_a_dual_mode_listener_an_ipv4_proxy_written_as_ipv4_is_still_trusted(string key, string value)
    {
        var seen = await SendAsync(new() { [key] = value }, IPAddress.Loopback);

        Assert.Equal("::ffff:127.0.0.1", seen.Original);
        Assert.Equal(Forged, seen.Source);
    }

    /// <summary>対照：IPv6 の中継機を IPv6 の範囲で書けば、IPv6 の接続は信用する。</summary>
    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    [Trait("Issue", "183-AC1")]
    public async Task Issue183_1_on_a_dual_mode_listener_an_ipv6_proxy_in_an_ipv6_range_is_still_trusted()
    {
        var seen = await SendAsync(new() { ["Zero:ReverseProxy:TrustedNetworks:0"] = "::1/128" }, IPAddress.IPv6Loopback);

        Assert.Equal("::1", seen.Original);
        Assert.Equal(Forged, seen.Source);
    }

    /// <summary>設定がないときも、IPv4 の接続元は IPv4 の形で後ろに渡る（制限とロックの鍵・監査・セッションの記録の接続元が同じ形になる）。</summary>
    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    [Trait("Issue", "183-AC1")]
    public async Task Issue183_1_without_proxy_settings_an_ipv4_client_is_passed_on_in_the_ipv4_form()
    {
        var seen = await SendAsync([], IPAddress.Loopback);

        Assert.Equal("::ffff:127.0.0.1", seen.Original);
        Assert.Equal("127.0.0.1", seen.Source);
    }

    /// <summary>
    /// 段数を2にしたとき、ミドルウェアは <c>X-Forwarded-For</c> の右から2つ目より先を使ってよいかを、右端の値（中継機が書いた利用者のアドレス）が
    /// 一覧にあるかで決める。中継機が IPv4 の利用者を <c>::ffff:a.b.c.d</c> の形で書くと、そこでも IPv6 の範囲の下位32ビットだけで照らされ、
    /// 利用者が左側に書いた偽の値が接続元になる。ヘッダーの中の写した形も IPv4 に直してから渡すことを確かめる。
    /// </summary>
    [Theory]
    [InlineData("203.0.113.9, ::ffff:10.0.0.5", "10.0.0.5")]
    [InlineData("203.0.113.9, [::ffff:10.0.0.5]:4321", "10.0.0.5")]
    [Trait("Req", "REQ-ACCESS-146-1")]
    [Trait("Issue", "183-AC1")]
    public async Task Issue183_1_with_two_hops_an_ipv4_client_written_in_the_mapped_form_is_not_taken_for_a_proxy(string header, string expected)
    {
        var seen = await SendAsync(
            new()
            {
                ["Zero:ReverseProxy:TrustedProxies:0"] = "127.0.0.1",
                ["Zero:ReverseProxy:TrustedNetworks:0"] = "2001:db8::/97",
                ["Zero:ReverseProxy:ForwardLimit"] = "2",
            },
            IPAddress.Loopback,
            header);

        Assert.Equal(expected, seen.Source);
    }

    /// <summary>対照：段数2で、右端が一覧の中継機なら、その左の値が接続元になる（段数2の処理そのものは効いている）。</summary>
    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    [Trait("Issue", "183-AC1")]
    public async Task Issue183_1_with_two_hops_a_listed_second_proxy_still_passes_the_client_on()
    {
        var seen = await SendAsync(
            new()
            {
                ["Zero:ReverseProxy:TrustedProxies:0"] = "127.0.0.1",
                ["Zero:ReverseProxy:TrustedNetworks:0"] = "2001:db8:1::/64",
                ["Zero:ReverseProxy:ForwardLimit"] = "2",
            },
            IPAddress.Loopback,
            "203.0.113.9, 2001:db8:1::5");

        Assert.Equal("203.0.113.9", seen.Source);
    }

    private sealed record Seen(string Original, string Source);

    /// <summary>IPv6 の自分宛て（<c>::1</c>）で待ち受け、つなげるか。</summary>
    private static readonly Lazy<bool> Ipv6LoopbackWorks = new(() =>
    {
        try
        {
            using var listener = new TcpListener(IPAddress.IPv6Loopback, 0);
            listener.Start();
            using var client = new TcpClient(AddressFamily.InterNetworkV6);
            client.Connect(IPAddress.IPv6Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    });

    private static async Task<Seen> SendAsync(Dictionary<string, string?> settings, IPAddress connectTo, string forwardedFor = Forged)
    {
        if (Environment.GetEnvironmentVariable("CLAUDE_CODE_REMOTE") == "true" && !Ipv6LoopbackWorks.Value)
        {
            Assert.Skip("IPv6 の自分宛ての接続ができないクラウドのセッションなので飛ばす（#681）。CI では流れる。");
        }

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://*:0"); // 本番の ASPNETCORE_HTTP_PORTS と同じ「すべてのアドレス」。ポートは空いているものを使う
        var proxy = ReverseProxy.Read(builder.Configuration);

        await using var app = builder.Build();
        app.Use((context, next) =>
        {
            context.Items["original"] = context.Connection.RemoteIpAddress?.ToString();
            return next(context);
        });
        app.UseZeroForwardedHeaders(proxy);
        app.MapGet("/", (HttpContext context) => $"{context.Items["original"]}|{context.Connection.RemoteIpAddress}");
        await app.StartAsync(Ct);

        var bound = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, new UriBuilder("http", connectTo.ToString(), bound.Port).Uri);
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        using var response = await client.SendAsync(request, Ct);
        response.EnsureSuccessStatusCode();
        var parts = (await response.Content.ReadAsStringAsync(Ct)).Split('|');
        await app.StopAsync(Ct);
        return new Seen(parts[0], parts[1]);
    }
}
