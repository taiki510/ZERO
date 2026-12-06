using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 設計メモ 7.4節（NFR-015 の1「全APIについての自動テスト」、REQ-703 の2・3）の共通の形の試験。
/// </summary>
[TestClass(DisableParallelization = true)] // 1つのアプリ・DBをクラスの試験で共有するので、ほかの試験と重ねない（TestParallelization.cs、#380）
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
        "GET /api/auth/session", // 認証の入口（#83）。Cookie の持ち主のセッションだけを答える。医療機関を入力に取らない。
        "POST /api/auth/login", // 認証の入口。医療機関は医療機関コードから決まる（設計メモ 3.3節）。
        "POST /api/auth/logout", // 認証の入口。Cookie の持ち主のセッションだけを終える。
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

    /// <summary>
    /// 医療機関IDになりうる名前か。医療機関コード（ログインの入力。設計メモ 3.3節）は医療機関IDではないので含めない。
    /// </summary>
    private static bool LooksLikeTenantId(string? name) =>
        name is not null && name.Contains("tenant", StringComparison.OrdinalIgnoreCase) && !name.Contains("code", StringComparison.OrdinalIgnoreCase);

    /// <summary>型そのもの（配列の要素、一覧などの型引数を含む）を、辿る対象の型にほどく。</summary>
    private static IEnumerable<Type> Unwrap(Type type)
    {
        if (type.HasElementType) { foreach (var t in Unwrap(type.GetElementType()!)) yield return t; yield break; }
        yield return type;
        if (type.IsGenericType) foreach (var arg in type.GetGenericArguments()) foreach (var t in Unwrap(arg)) yield return t;
    }

    /// <summary>
    /// 医療機関IDの型か。null を許す形（TenantId?）、配列・一覧の要素（List&lt;TenantId&gt;、TenantId[]）まで辿って比べる
    /// （型の名前の完全一致だけでは Nullable`1 や一覧の中の型を取りこぼす。#102 のレビュー）。
    /// </summary>
    internal static bool IsTenantIdType(Type type) => Unwrap(type).Any(t => t.Name == "TenantId");

    private static IEnumerable<string> TenantIdMembers(Type type, HashSet<Type> seen, int depth)
    {
        foreach (var t in Unwrap(type))
        {
            if (depth > 4 || t.Namespace is null || t.Namespace.StartsWith("System", StringComparison.Ordinal)
                || t.Namespace.StartsWith("Microsoft", StringComparison.Ordinal) || !seen.Add(t)) continue;

            foreach (var prop in t.GetProperties())
            {
                if (LooksLikeTenantId(prop.Name) || IsTenantIdType(prop.PropertyType)) yield return $"{t.Name}.{prop.Name}";
                else foreach (var nested in TenantIdMembers(prop.PropertyType, seen, depth + 1)) yield return nested;
            }
        }
    }

    /// <summary>
    /// エンドポイントが、要求から医療機関IDを受け取っていないかを調べる（設計メモ 3.1節）。
    /// DIで受け取るサービス（ITenantContext・ITenantDirectory など）は要求の入力ではないので対象にしない。
    /// 医療機関コード（3.3節のログインの入力）は医療機関IDではないので許す。
    /// </summary>
    internal static List<string> FindTenantIdInputs(IEnumerable<RouteEndpoint> endpoints, IServiceProviderIsService services)
    {
        var problems = new List<string>();
        foreach (var e in endpoints)
        {
            foreach (var p in e.RoutePattern.Parameters)
                if (LooksLikeTenantId(p.Name)) problems.Add($"{e.RoutePattern.RawText}: ルートの引数 {p.Name}");

            if (e.Metadata.GetMetadata<System.Reflection.MethodInfo>() is not { } method) continue;
            foreach (var param in method.GetParameters())
            {
                if (services.IsService(param.ParameterType) || param.GetCustomAttributes(false).Any(a => a.GetType().Name == "FromServicesAttribute"))
                    continue;

                if (LooksLikeTenantId(param.Name) || IsTenantIdType(param.ParameterType)
                    || param.GetCustomAttributes(false).Any(a => a.GetType().Name == "FromHeaderAttribute"))
                    problems.Add($"{e.RoutePattern.RawText}: 処理の引数 {param.ParameterType.Name} {param.Name}");
                else
                    // 本文などの型の公開プロパティ（入れ子・配列・一覧の要素も辿る）に医療機関IDがないか。
                    foreach (var path in TenantIdMembers(param.ParameterType, [], 0))
                        problems.Add($"{e.RoutePattern.RawText}: 引数の型 {param.ParameterType.Name} の {path}");
            }
        }

        return problems;
    }

    [Fact]
    [Trait("Req", "REQ-703-5")]
    public void REQ703_5_no_endpoint_takes_a_tenant_id_or_tenant_header_as_input()
    {
        // 医療機関IDを引数に取る・医療機関を切り替えるエンドポイントを作らない（設計メモ 3.1節、REQ-703 の5）。
        using var client = factory.CreateClient();

        var problems = FindTenantIdInputs(
            factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>(),
            factory.Services.GetRequiredService<IServiceProviderIsService>());

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    // --- REQ703_5 の判定そのものの試験（設計メモ 3.3節のログインの入口が落ちず、3.1節が禁じる形で落ちること）---

    internal interface ITenantContext;
    internal interface ITenantDirectory;
    internal sealed record LoginRequest(string TenantCode, string LoginId, string Password);
    internal sealed record OrderLine(Guid TenantId, string Item);
    internal sealed record OrderBody(Guid TenantId);
    internal sealed record OrderListBody(List<OrderLine> Lines);
    internal sealed record OrderArrayBody(OrderLine[] Lines);

    private sealed class StubServices : IServiceProviderIsService
    {
        public bool IsService(Type serviceType) => serviceType == typeof(ITenantContext) || serviceType == typeof(ITenantDirectory);
    }

    internal static Task LoginHandler(LoginRequest body, ITenantDirectory directory, ITenantContext tenantContext) => Task.CompletedTask;
    internal static Task BodyWithTenantId(OrderBody body) => Task.CompletedTask;
    internal static Task BodyWithListOfTenantId(OrderListBody body) => Task.CompletedTask;
    internal static Task BodyWithArrayOfTenantId(OrderArrayBody body) => Task.CompletedTask;
    internal static Task ParameterTenantId(Guid tenantId) => Task.CompletedTask;

    // 名前に tenant を含まなくても、型が医療機関ID（null を許す形・一覧・配列を含む）なら違反（#102 のレビューの推奨）。
    internal sealed record ScopeFilterBody(Zero.Kernel.Identifiers.TenantId? Scope);
    internal sealed record BatchBody(List<Zero.Kernel.Identifiers.TenantId> Targets);
    internal static Task NullableTenantIdParameter(Zero.Kernel.Identifiers.TenantId? scope) => Task.CompletedTask;
    internal static Task ArrayOfTenantIdParameter(Zero.Kernel.Identifiers.TenantId[] scopes) => Task.CompletedTask;
    internal static Task BodyWithNullableTenantId(ScopeFilterBody body) => Task.CompletedTask;
    internal static Task BodyWithListOfTenantIdValues(BatchBody body) => Task.CompletedTask;

    private static RouteEndpoint EndpointOf(string pattern, Delegate handler) =>
        new(_ => Task.CompletedTask, Microsoft.AspNetCore.Routing.Patterns.RoutePatternFactory.Parse(pattern), 0,
            new Microsoft.AspNetCore.Http.EndpointMetadataCollection(handler.Method), "試験用");

    [Fact]
    [Trait("Req", "REQ-703-5")]
    public void REQ703_5_the_login_entrance_with_a_tenant_code_and_di_services_is_not_a_violation()
    {
        var login = EndpointOf("/api/auth/login", LoginHandler);

        Assert.Empty(FindTenantIdInputs([login], new StubServices()));
    }

    [Theory]
    [InlineData("/api/orders", nameof(BodyWithTenantId))]
    [InlineData("/api/orders-list", nameof(BodyWithListOfTenantId))]
    [InlineData("/api/orders-array", nameof(BodyWithArrayOfTenantId))]
    [InlineData("/api/orders/by-param", nameof(ParameterTenantId))]
    [InlineData("/api/orders/nullable-param", nameof(NullableTenantIdParameter))]
    [InlineData("/api/orders/array-param", nameof(ArrayOfTenantIdParameter))]
    [InlineData("/api/orders/nullable-body", nameof(BodyWithNullableTenantId))]
    [InlineData("/api/orders/list-body", nameof(BodyWithListOfTenantIdValues))]
    [Trait("Req", "REQ-703-5")]
    public void REQ703_5_an_endpoint_taking_a_tenant_id_is_a_violation(string pattern, string handlerName)
    {
        var handler = typeof(ApiIsolationHarnessTests).GetMethod(handlerName, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var endpoint = new RouteEndpoint(_ => Task.CompletedTask, Microsoft.AspNetCore.Routing.Patterns.RoutePatternFactory.Parse(pattern), 0,
            new Microsoft.AspNetCore.Http.EndpointMetadataCollection(handler), "試験用");

        Assert.Single(FindTenantIdInputs([endpoint], new StubServices()));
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
