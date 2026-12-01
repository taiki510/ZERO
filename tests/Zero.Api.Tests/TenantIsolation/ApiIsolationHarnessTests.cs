using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 設計メモ 7.4節（NFR-015 の1「全APIについての自動テスト」、REQ-703 の2・3）の共通の形の試験。
/// </summary>
public sealed class ApiIsolationHarnessTests(ZeroApiFactory factory) : IClassFixture<ZeroApiFactory>
{
    /// <summary>認証なしで応答してよいエンドポイント（NFR-001 の3。死活確認など。医療機関で分けるデータを返さない）。</summary>
    private static readonly HashSet<string> AnonymousAllowed = new(StringComparer.OrdinalIgnoreCase)
    {
        "GET /healthz",
        "GET {*path:nonfile}", // 画面（SPA）の静的ファイルの受け皿。データを返さない。
        "HEAD {*path:nonfile}",
        "* /api/{**path}", // 存在しないAPIに 404 を返すだけ（Program.cs の MapFallback）。
        "GET /api/system/status", // platform.instance は医療機関で分けない。応答はシステム全体の稼働状態だけ。
    };

    /// <summary>方法の情報がないエンドポイント（すべての方法を受ける）は "*" として数える。取りこぼして緩い側に倒さない。</summary>
    internal static IEnumerable<string> EndpointKeys(RouteEndpoint e)
    {
        var methods = e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
        return methods is { Count: > 0 } ? methods.Select(m => $"{m} {e.RoutePattern.RawText}") : [$"* {e.RoutePattern.RawText}"];
    }

    private static List<ITenantIsolationCase> DiscoverCases() =>
        typeof(ApiIsolationHarnessTests).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(ITenantIsolationCase).IsAssignableFrom(t))
            .Select(t => (ITenantIsolationCase)Activator.CreateInstance(t)!)
            .ToList();

    [Fact]
    [Trait("Req", "NFR-015-1")]
    public void NFR015_1_every_registered_endpoint_has_an_isolation_case_or_is_on_the_anonymous_list()
    {
        using var client = factory.CreateClient(); // アプリを起動する

        var registered = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .SelectMany(EndpointKeys)
            .Where(key => !AnonymousAllowed.Contains(key))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var covered = DiscoverCases().Select(c => $"{c.Method} {c.RoutePattern}").ToHashSet(StringComparer.OrdinalIgnoreCase);

        var uncovered = registered.Except(covered).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var stale = covered.Except(registered).OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.True(uncovered.Count == 0, "分離の事例がないエンドポイント：" + string.Join(", ", uncovered));
        Assert.True(stale.Count == 0, "登録されていないエンドポイントの事例：" + string.Join(", ", stale));
    }

    private static IEnumerable<string> TenantLikeMembers(Type type, HashSet<Type> seen, int depth)
    {
        if (depth > 4 || type.Namespace is null || type.Namespace.StartsWith("System", StringComparison.Ordinal)
            || type.Namespace.StartsWith("Microsoft", StringComparison.Ordinal) || !seen.Add(type)) yield break;

        foreach (var prop in type.GetProperties())
        {
            if (prop.Name.Contains("tenant", StringComparison.OrdinalIgnoreCase)) yield return $"{type.Name}.{prop.Name}";
            else
                foreach (var nested in TenantLikeMembers(prop.PropertyType, seen, depth + 1)) yield return nested;
        }
    }

    [Fact]
    [Trait("Req", "REQ-703-5")]
    public void REQ703_5_no_endpoint_takes_a_tenant_id_or_tenant_header_as_input()
    {
        // 医療機関IDを引数に取る・医療機関を切り替えるエンドポイントを作らない（設計メモ 3.1節、REQ-703 の5）。
        using var client = factory.CreateClient();

        var problems = new List<string>();
        foreach (var e in factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            foreach (var p in e.RoutePattern.Parameters)
                if (p.Name.Contains("tenant", StringComparison.OrdinalIgnoreCase)) problems.Add($"{e.RoutePattern.RawText}: ルートの引数 {p.Name}");

            if (e.Metadata.GetMetadata<System.Reflection.MethodInfo>() is { } method)
                foreach (var param in method.GetParameters())
                    if (param.Name?.Contains("tenant", StringComparison.OrdinalIgnoreCase) == true
                        || param.ParameterType.Name.Contains("Tenant", StringComparison.Ordinal) && param.ParameterType.Name != "ITenantContext"
                        || param.GetCustomAttributes(false).Any(a => a.GetType().Name == "FromHeaderAttribute"))
                        problems.Add($"{e.RoutePattern.RawText}: 処理の引数 {param.ParameterType.Name} {param.Name}");
                    else
                        // 本文などの型の公開プロパティ（入れ子も辿る）に医療機関IDがないか。
                        foreach (var path in TenantLikeMembers(param.ParameterType, [], 0))
                            problems.Add($"{e.RoutePattern.RawText}: 引数の型 {param.ParameterType.Name} の {path}");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    [Trait("Req", "NFR-015-1")]
    public void NFR015_1_an_endpoint_without_http_method_metadata_is_not_dropped_from_the_coverage()
    {
        var endpoint = new RouteEndpoint(_ => Task.CompletedTask, Microsoft.AspNetCore.Routing.Patterns.RoutePatternFactory.Parse("/api/anything"), 0, new Microsoft.AspNetCore.Http.EndpointMetadataCollection(), "試験用");

        Assert.Equal(["* /api/anything"], EndpointKeys(endpoint));
    }

    [Fact]
    [Trait("Req", "REQ-703-2")]
    public void REQ703_2_bodies_that_differ_only_in_trace_id_count_as_the_same_response()
    {
        const string a = """{"type":"about:blank","title":"見つかりません","status":404,"traceId":"00-aaa-bbb-00"}""";
        const string b = """{"traceId":"00-ccc-ddd-00","status":404,"title":"見つかりません","type":"about:blank"}""";
        const string c = """{"type":"about:blank","title":"権限がありません","status":404,"traceId":"00-aaa-bbb-00"}""";

        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(a, b));
        Assert.False(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(a, c));
    }

    [Fact]
    [Trait("Req", "REQ-703-3")]
    public void REQ703_3_a_body_containing_the_other_tenants_id_or_marker_is_detected()
    {
        var id = Guid.Parse("b0000000-0000-4000-8000-0000000000b1");
        var b = new OtherTenantData(new Dictionary<string, Guid> { ["patientId"] = id }, "カクウビーイチロウ");

        Assert.True(ApiIsolationAssertions.BodyHidesOtherTenant("""{"items":[]}""", b));
        Assert.False(ApiIsolationAssertions.BodyHidesOtherTenant($$"""{"id":"{{id}}"}""", b));
        Assert.False(ApiIsolationAssertions.BodyHidesOtherTenant("""{"name":"カクウビーイチロウ"}""", b));
    }
}
