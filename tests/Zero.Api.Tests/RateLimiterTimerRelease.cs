using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Zero.Api.Tests;

/// <summary>
/// 試験で起動したアプリを止めた後に、ASP.NET Core の回数の制限の部品（RateLimitingMiddleware）が中で作る制限器を破棄する（#357）。
/// </summary>
/// <remarks>
/// <para>
/// RateLimitingMiddleware は、エンドポイントの方針から制限器（PartitionedRateLimiter）を作る。この制限器は100ミリ秒ごとのタイマーで
/// 片付けを回し、ミドルウェアが破棄の口を持たないので、アプリを止めても止まらない。タイマーは作られたときの実行文脈を持ち続け、
/// 試験の起動の仕組み（WebApplicationFactory の HostFactoryResolver の AsyncLocal）を通じて、止めたアプリ全体（DI・DB の接続の部品・
/// 試験の部品）をつかんだままにする。試験はアプリを1件ごとに起動するので、全件で約1,900本のタイマーと、アプリ1つあたり約3MBが残り、
/// 後半ほど遅くなって CI の20分の上限を超えた（dotnet-dump の gcroot で確かめた。#357 の PR に記録）。
/// </para>
/// <para>
/// 製品のアプリは1つの処理で1回だけ起動するので、この残りは問題にならない。製品のコードは変えず、試験の側で、止めたアプリの
/// パイプラインからミドルウェアを探し、その制限器を破棄する。探し方は型だけに頼り（ミドルウェアの型名と、
/// PartitionedRateLimiter&lt;HttpContext&gt; の型の欄）、内部の欄の名前には頼らない。見つからなければ例外にする
/// （枠組みの更新で探せなくなったら、黙って遅くなるのでなく試験が落ちて気づく）。
/// </para>
/// </remarks>
internal static class RateLimiterTimerRelease
{
    private const string MiddlewareTypeName = "Microsoft.AspNetCore.RateLimiting.RateLimitingMiddleware";

    /// <summary>起動した直後のアプリから、パイプラインの入口（試験のサーバー）を覚えておく。止めた後は DI から引けないため。</summary>
    public static object? CaptureServer(IHost host) => host.Services.GetService<IServer>();

    /// <summary>止めたアプリのパイプラインにある RateLimitingMiddleware の制限器をすべて破棄し、破棄した数を返す。</summary>
    public static async ValueTask<int> ReleaseAsync(object server)
    {
        var limiters = FindLimiters(server);
        if (limiters.Count == 0)
        {
            throw new InvalidOperationException(
                $"止めたアプリのパイプラインに {MiddlewareTypeName} の制限器が見つかりません。ASP.NET Core の更新で中の形が変わった可能性があります" +
                "（tests/Zero.Api.Tests/RateLimiterTimerRelease.cs、#357）。");
        }

        foreach (var limiter in limiters)
        {
            await limiter.DisposeAsync();
        }

        return limiters.Count;
    }

    internal static List<PartitionedRateLimiter<HttpContext>> FindLimiters(object root)
    {
        var found = new List<PartitionedRateLimiter<HttpContext>>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<object>();
        queue.Enqueue(root);
        while (queue.Count > 0 && seen.Count < 20_000)
        {
            var current = queue.Dequeue();
            if (!seen.Add(current))
            {
                continue;
            }

            var type = current.GetType();
            var isMiddleware = type.FullName == MiddlewareTypeName;
            foreach (var field in AllInstanceFields(type))
            {
                var value = field.GetValue(current);
                if (value is null)
                {
                    continue;
                }

                if (isMiddleware && value is PartitionedRateLimiter<HttpContext> limiter)
                {
                    found.Add(limiter);
                    continue;
                }

                if (value is Delegate d)
                {
                    foreach (var each in d.GetInvocationList())
                    {
                        if (each.Target is { } target)
                        {
                            queue.Enqueue(target);
                        }
                    }
                }
                else if (IsPipelinePart(value.GetType()))
                {
                    queue.Enqueue(value);
                }
            }
        }

        return found;
    }

    /// <summary>パイプラインをたどるときに中を見る型：ASP.NET Core の部品と、ラムダの閉包。DI のコンテナや一般の型には入らない。</summary>
    private static bool IsPipelinePart(Type type) =>
        !type.IsValueType
        && !typeof(IServiceProvider).IsAssignableFrom(type)
        && (type.Namespace?.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) == true
            || type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false));

    private static IEnumerable<FieldInfo> AllInstanceFields(Type? type)
    {
        for (; type is not null && type != typeof(object); type = type.BaseType)
        {
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (!field.FieldType.IsValueType)
                {
                    yield return field;
                }
            }
        }
    }
}
