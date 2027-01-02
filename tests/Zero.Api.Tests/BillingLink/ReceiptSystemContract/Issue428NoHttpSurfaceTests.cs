using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Zero.Api.Tests.BillingLink.ReceiptSystemContract;

/// <summary>
/// #428（BL-2）の受入条件8：故障の値と試験用の手段（2つの受付を作る、レセコンの側を直す、レセコンの側で受付を作る、模擬が知る符号を入れる）は、
/// 試験の工場と開発の初期データからだけ使い、製品の HTTP の口にしない（billing-link.md 10.2 の「制御用の API は作らない」。PR #435 のセキュリティの推奨3。
/// 製品に入ると、認証済みの者がレセコンの受付を偽って作り、結び付けを誘える）。
/// 今の main でも通る守りなので Pending にしない（実装で口を足したら落ちる）。
/// <para>
/// 守りの柱は次の2つ（PR #457 のセキュリティの必須1。経路の名前の禁止の語は、名前を変えれば抜けるので柱にしない）：
/// (1) どの口の処理も、模擬の相手のアセンブリの型を引数に受けない（模擬を DI から受けて手段を呼ぶ口を落とす）。
/// (2) DI から取り出せる模擬の相手の型（部品の口 <c>IReceiptSystemAdapter</c> の中身を含む）の公開の手段は、部品の口と、
///     main に前からある観察の口（billing-link.md 10.1 の <c>Received</c>・<c>PendingCalls</c>・<c>Reset</c>）だけ。
///     #428 の試験用の手段（知る符号を入れる、故障の場面、2つの受付、レセコンの側で作る・直す・取り消す）は、DI に登録しない別の型に置く
///     （口の処理が <c>HttpContext.RequestServices</c> や部品の口の型変換で模擬にたどり着いても、試験用の手段は呼べない）。
/// </para>
/// </summary>
public sealed class Issue428NoHttpSurfaceTests : BillingLinkTestBase
{
    /// <summary>部品の口（billing-link-m3.md 5節）。</summary>
    private static readonly string[] AdapterMethods =
    [
        "SubmitVisitAsync", "FindVisitAsync", "ListVisitsAsync", "MarkAwaitingBillingAsync",
        "SubmitMedicalDataAsync", "FindMedicalDataAsync", "DeleteMedicalDataAsync", // #430（billing-medical-data.md 5節の口）
        "CancelVisitAsync", // #431（billing-link-m3.md 12.7 の口）
        "FindSettlementsAsync", // #542（billing-link-m3.md 14.7 の口）
        "FindPatientAsync", "DescribeTraits", // #1636（orca-adapter.md 4.1・4.5 の口）
    ];

    /// <summary>main に前からある、試験のコードが使う観察の口（billing-link.md 10.1）。#428 の試験用の手段はここに足さない。</summary>
    private static readonly string[] ObservationMethods =
    [
        "Received", "PendingCalls", "Reset",
        "ReceivedMedicalData", "AwaitingBillingMarks", // #430（billing-medical-data.md 5.2 の観察の口。読むだけ。手で置く・故障の手段は MockReceiptSystemControl）
    ];

    private static readonly string[] ObjectMethods = ["Equals", "GetHashCode", "ToString", "GetType"];

    private IServiceCollection? _registered;

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.ConfigureServices(services => _registered = services); // アプリの登録の後に呼ばれる（BillingLinkTestBase の差し替えと同じ時点）
    }

    private static Assembly MockAssembly => BillingReflection.Find("MockReceiptSystem").Assembly;

    private static bool FromMock(Type type, Assembly mock) =>
        type.Assembly == mock
        || (type.HasElementType && FromMock(type.GetElementType()!, mock))
        || (type.IsGenericType && type.GetGenericArguments().Any(a => FromMock(a, mock)));

    /// <summary>取り出せたものの公開の手段が、部品の口と観察の口だけであること。</summary>
    private static void AssertOnlyAllowedSurface(object instance, string how)
    {
        var allowed = AdapterMethods.Concat(ObservationMethods).Concat(ObjectMethods).ToHashSet(StringComparer.Ordinal);
        var type = instance.GetType();
        var extra = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Where(m => !m.IsSpecialName && m.Name != "<Clone>$" && m.Name != "Deconstruct" && !allowed.Contains(m.Name))
            .Select(m => m.Name)
            .Distinct()
            .ToList();
        Assert.True(extra.Count == 0,
            $"DI から取り出せる {type.Name}（{how}）に、部品の口と観察の口のほかの公開の手段がある：{string.Join(", ", extra)}。" +
            "試験用の手段は DI に登録しない別の型に置く（#428 の受入条件8）。");
        var handles = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Where(p => p.GetIndexParameters().Length == 0 && p.PropertyType.Assembly == MockAssembly)
            .Select(p => p.Name)
            .ToList();
        Assert.True(handles.Count == 0, $"DI から取り出せる {type.Name}（{how}）が、模擬の相手の型を公開の項目で渡す：{string.Join(", ", handles)}。");
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-108")]
    public void AC8_no_endpoint_handler_takes_a_type_of_the_mock_receipt_system_as_a_parameter()
    {
        _ = NewBrowser();
        var mock = MockAssembly;
        var endpoints = Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        Assert.NotEmpty(endpoints);

        var offending = endpoints
            .Select(e => (Route: e.RoutePattern.RawText ?? "", Handler: e.Metadata.OfType<MethodInfo>().FirstOrDefault()))
            .Where(e => e.Handler is not null && e.Handler.GetParameters().Any(p => FromMock(p.ParameterType, mock)))
            .Select(e => e.Route)
            .ToList();

        Assert.True(offending.Count == 0, "模擬の相手の型を引数に受ける口がある（試験用の手段を HTTP に出せる）：" + string.Join(", ", offending));
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-108")]
    public void AC8_the_test_means_cannot_be_taken_from_the_app_services()
    {
        _ = NewBrowser();
        Assert.NotNull(_registered);
        var mock = MockAssembly;
        var adapterType = BillingReflection.Find("IReceiptSystemAdapter");

        // (a) 登録のうち、模擬の相手の型か部品の口に当たるもの。取り出して、公開の手段を見る（部品の口から型変換でたどり着く中身も含む）
        var registrations = _registered!.ToList()
            .Where(d => !d.IsKeyedService && !d.ServiceType.IsGenericTypeDefinition)
            .Where(d => d.ServiceType == adapterType || d.ServiceType.Assembly == mock || d.ImplementationType?.Assembly == mock || d.ImplementationInstance?.GetType().Assembly == mock)
            .ToList();
        Assert.Contains(registrations, d => d.ServiceType == adapterType); // 確かめの対象が空で通らない
        foreach (var registration in registrations)
        {
            var instance = Services.GetService(registration.ServiceType);
            if (instance is not null) AssertOnlyAllowedSurface(instance, "登録 " + registration.ServiceType.Name);
        }

        // (b) 模擬の相手のアセンブリのどの型も、登録の形によらず、取り出せるなら同じ決まりに従う（試験用の手段の型は取り出せない）
        Type[] types;
        try { types = mock.GetTypes(); } catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t is not null).ToArray()!; }
        foreach (var type in types.Where(t => !t.IsGenericTypeDefinition && !t.IsNested && !t.IsEnum && !t.IsValueType && t != typeof(object)))
        {
            object? instance;
            try { instance = Services.GetService(type); }
            catch (InvalidOperationException) { continue; } // 登録はあるが作れない型は、口の処理からも取り出せない
            if (instance is not null) AssertOnlyAllowedSurface(instance, "型 " + type.Name);
        }
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-108")]
    public void AC8_the_mock_receipt_system_assembly_does_not_reference_asp_net_core()
    {
        var mock = BillingReflection.Find("MockReceiptSystem").Assembly;

        var web = mock.GetReferencedAssemblies().Where(n => n.Name?.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) == true).Select(n => n.Name).ToList();

        Assert.Empty(web); // 模擬の相手は HTTP の口を自分で持たない
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-108")]
    public void AC8_no_endpoint_of_the_app_is_handled_by_the_mock_or_exposes_a_mock_or_receipt_side_control_route()
    {
        _ = NewBrowser();
        var mockAssembly = BillingReflection.Find("MockReceiptSystem").Assembly;
        var endpoints = Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        Assert.NotEmpty(endpoints);

        foreach (var endpoint in endpoints)
        {
            var route = endpoint.RoutePattern.RawText ?? "";
            Assert.DoesNotContain("mock", route, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("fault", route, StringComparison.OrdinalIgnoreCase);
            var handler = endpoint.Metadata.OfType<MethodInfo>().FirstOrDefault();
            Assert.False(handler?.DeclaringType?.Assembly == mockAssembly, $"模擬の相手のメソッドが HTTP の口になっている：{route}");
        }
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-108")]
    public void AC8_the_test_means_are_not_on_the_adapter_interface_the_product_resolves()
    {
        var port = BillingReflection.Find("IReceiptSystemAdapter");
        var allowed = new[]
        {
            "SubmitVisitAsync", "FindVisitAsync", "ListVisitsAsync", "MarkAwaitingBillingAsync", // billing-link-m3.md 5節の口
            "SubmitMedicalDataAsync", "FindMedicalDataAsync", "DeleteMedicalDataAsync", // billing-medical-data.md 5節の口（#430）
            "CancelVisitAsync", // billing-link-m3.md 12.7 の口（#431）
            "FindSettlementsAsync", // billing-link-m3.md 14.7 の口（#542）
            "FindPatientAsync", "DescribeTraits", // orca-adapter.md 4.1・4.5 の口（#1636）
        };

        var extra = port.GetMethods().Select(m => m.Name).Where(n => !allowed.Contains(n)).ToList();

        Assert.Empty(extra); // 試験用の手段は部品の口（製品の BillingLink が使う）に出さず、模擬の相手の型にだけ置く
    }
}
