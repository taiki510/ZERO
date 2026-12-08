using System.Collections;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// #417（順1。docs/specs/fhir-read-batch.md v0.2 の 5.1）の受入試験が、まだない <c>IFhirReadPort.ReadBatchAsync</c> を名前で引いて呼ぶための部品。
/// 実装より先に書いた試験なので、メソッドを直接参照すると試験の部品全体がコンパイルできなくなる（FhirReadReflection と同じ事情）。
/// 設計メモが決めていなくて推測した点（食い違えば、ここだけを直す）：
/// B1 FhirReadService の束の読みは、1件の読みと同じく <c>ReadBatchAsync(FhirClient, IReadOnlyList&lt;FhirReadRequest&gt;, CancellationToken)</c>（public・internal のどちらでもよい）。
///    設計メモの 4.2・5.1 に書かれているのは口の IFhirReadPort.ReadBatchAsync だけ。範囲を限った試験用のクライアントで束を読む試験（T-BA3）だけがこれに頼る。
/// </summary>
internal static class FhirBatchReflection
{
    public static MethodInfo BatchMethod =>
        FhirReadReflection.PortType.GetMethod("ReadBatchAsync") ?? throw new InvalidOperationException("#417 の実装前：IFhirReadPort.ReadBatchAsync がまだない");

    /// <summary>List&lt;FhirReadRequest&gt;（IReadOnlyList&lt;FhirReadRequest&gt; として渡せる）。</summary>
    public static object NewEntries(IEnumerable<object> requests)
    {
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(FhirReadReflection.RequestType))!;
        foreach (var request in requests) list.Add(request);
        return list;
    }

    public static Task<(int Status, string Json)> ReadBatchViaPortAsync(object port, IEnumerable<object> requests, CancellationToken ct) =>
        AwaitResponseAsync((Task)BatchMethod.Invoke(port, [NewEntries(requests), ct])!);

    /// <summary>範囲を限った試験用のクライアントで束を読む（推測 B1）。</summary>
    public static Task<(int Status, string Json)> ReadBatchViaServiceAsync(IServiceProvider services, string clientId, IEnumerable<string> scopes, IEnumerable<object> requests, CancellationToken ct)
    {
        var serviceType = FhirReadReflection.ServiceType;
        var service = services.GetService(serviceType) ?? ActivatorUtilities.CreateInstance(services, serviceType);
        var client = FhirReadReflection.NewClient(clientId, scopes);
        var method = serviceType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(m => m.Name == "ReadBatchAsync" && m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == FhirReadReflection.ClientType);
        return AwaitResponseAsync((Task)method.Invoke(service, [client, NewEntries(requests), ct])!);
    }

    private static async Task<(int Status, string Json)> AwaitResponseAsync(Task task)
    {
        await task;
        var response = task.GetType().GetProperty("Result")!.GetValue(task)!;
        var type = FhirReadReflection.ResponseType;
        return ((int)type.GetProperty("StatusCode")!.GetValue(response)!, (string)type.GetProperty("Json")!.GetValue(response)!);
    }
}
