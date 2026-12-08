using System.Reflection;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Zero.Api.Tests.BillingLink.ReceiptSystemContract;

/// <summary>
/// #428（BL-2）の受入条件8：故障の値と試験用の手段（2つの受付を作る、レセコンの側を直す、レセコンの側で受付を作る、模擬が知る符号を入れる）は、
/// 試験の工場と開発の初期データからだけ使い、製品の HTTP の口にしない（billing-link.md 10.2 の「制御用の API は作らない」。PR #435 のセキュリティの推奨3。
/// 製品に入ると、認証済みの者がレセコンの受付を偽って作り、結び付けを誘える）。
/// 今の main でも通る守りなので Pending にしない（実装で口を足したら落ちる）。
/// </summary>
public sealed class Issue428NoHttpSurfaceTests : BillingLinkTestBase
{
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
        var allowed = new[] { "SubmitVisitAsync", "FindVisitAsync", "ListVisitsAsync", "MarkAwaitingBillingAsync" }; // billing-link-m3.md 5節の口

        var extra = port.GetMethods().Select(m => m.Name).Where(n => !allowed.Contains(n)).ToList();

        Assert.Empty(extra); // 試験用の手段は部品の口（製品の BillingLink が使う）に出さず、模擬の相手の型にだけ置く
    }
}
