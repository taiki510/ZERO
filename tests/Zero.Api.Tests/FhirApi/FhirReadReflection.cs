using System.Collections;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// #308 の受入試験が、まだない型（設計メモ docs/specs/fhir-read-api.md v0.3 の 4.2）を名前で引いて使うための部品。
/// 実装より先に書いた試験なので、型を直接参照すると試験の部品全体がコンパイルできなくなる。そこで、設計メモに書かれた名前（名前空間・型・メンバー）だけで
/// 反射を使って呼ぶ。実装が入ったら、直接の参照に置き換えてよい（確かめる中身は変えない）。
/// 設計メモが決めていなくて推測した点（食い違えば、ここだけを直す）：
/// R1 FhirReadRequest・FhirReadResponse は 4.2 の位置引数の record（コンストラクタの引数の順と名前がそのまま）。
/// R2 FhirClientId は文字列を1つ取るコンストラクタか、静的な Parse(string) を持つ。FhirScope は静的な Parse(string)（7.2 の書き方を解釈する）か、文字列を1つ取るコンストラクタを持つ。
/// R3 FhirReadService は DI に登録される（なければ ActivatorUtilities で作る）。ReadAsync(FhirClient, FhirReadRequest, CancellationToken) は public・internal のどちらでもよい。
/// R4 アセンブリ名は Zero.Contracts.FhirRead と Zero.Modules.FhirApi（4.1）。
/// </summary>
internal static class FhirReadReflection
{
    public const string ContractsAssembly = "Zero.Contracts.FhirRead";
    public const string FhirApiAssembly = "Zero.Modules.FhirApi";

    public static Type PortType => Find($"{ContractsAssembly}.IFhirReadPort", ContractsAssembly);

    public static Type RequestType => Find($"{ContractsAssembly}.FhirReadRequest", ContractsAssembly);

    public static Type ResponseType => Find($"{ContractsAssembly}.FhirReadResponse", ContractsAssembly);

    public static Type ServiceType => Find($"{FhirApiAssembly}.FhirReadService", FhirApiAssembly);

    public static Type ClientType => Find($"{FhirApiAssembly}.FhirClient", FhirApiAssembly);

    public static Type Find(string fullName, string assembly) =>
        Type.GetType($"{fullName}, {assembly}", throwOnError: false)
        ?? throw new InvalidOperationException($"#308 の実装前：型 {fullName}（{assembly}）がまだない");

    public static object NewRequest(string resourceType, string? id, IReadOnlyList<KeyValuePair<string, string>> parameters) =>
        Activator.CreateInstance(RequestType, resourceType, id, parameters)
        ?? throw new InvalidOperationException("FhirReadRequest を作れない");

    /// <summary>IFhirReadPort.ReadAsync を呼ぶ。</summary>
    public static Task<(int Status, string Json)> ReadViaPortAsync(object port, object request, CancellationToken ct)
    {
        var method = PortType.GetMethod("ReadAsync") ?? throw new InvalidOperationException("IFhirReadPort.ReadAsync がない");
        return AwaitResponseAsync((Task)method.Invoke(port, [request, ct])!);
    }

    /// <summary>FhirReadService.ReadAsync を、試験用のクライアント（範囲を限ったもの）で呼ぶ（4.2 の「試験」、T-Z9）。</summary>
    public static Task<(int Status, string Json)> ReadViaServiceAsync(IServiceProvider services, string clientId, IEnumerable<string> scopes, object request, CancellationToken ct)
    {
        var service = services.GetService(ServiceType) ?? ActivatorUtilities.CreateInstance(services, ServiceType);
        var client = NewClient(clientId, scopes);
        var method = ServiceType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(m => m.Name == "ReadAsync" && m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == ClientType);
        return AwaitResponseAsync((Task)method.Invoke(service, [client, request, ct])!);
    }

    /// <summary>職員に求める操作は 7.2 の zero-care-support と同じ4つにそろえる（T-Z9 は 7.1 の2だけを効かせる）。</summary>
    public static object NewClient(string clientId, IEnumerable<string> scopes)
    {
        var ctor = ClientType.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Single(c => c.GetParameters().Length == 3);
        var parameters = ctor.GetParameters();
        var idType = parameters[0].ParameterType;
        var scopeType = parameters[1].ParameterType.GetGenericArguments()[0];
        var operationType = parameters[2].ParameterType.GetGenericArguments()[0];

        var id = FromString(idType, clientId);
        var scopeSet = (IEnumerable)Activator.CreateInstance(typeof(HashSet<>).MakeGenericType(scopeType))!;
        var addScope = scopeSet.GetType().GetMethod("Add")!;
        foreach (var scope in scopes) addScope.Invoke(scopeSet, [FromString(scopeType, scope)]);

        var operationSet = Activator.CreateInstance(typeof(HashSet<>).MakeGenericType(operationType))!;
        var addOperation = operationSet.GetType().GetMethod("Add")!;
        foreach (var name in new[] { "care.task.read", "care.extraction.run", "care.task.handle", "care.enrollment.manage" })
        {
            addOperation.Invoke(operationSet, [Zero.Modules.Access.Operation.Find(name) ?? throw new InvalidOperationException($"操作 {name} がない")]);
        }

        return ctor.Invoke([id, scopeSet, operationSet]);
    }

    private static object FromString(Type type, string value)
    {
        var parse = type.GetMethod("Parse", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, [typeof(string)]);
        if (parse is not null) return parse.Invoke(null, [value])!;
        var ctor = type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, [typeof(string)]);
        if (ctor is not null) return ctor.Invoke([value]);
        throw new InvalidOperationException($"{type.FullName} を文字列から作れない（推測 R2 を直す）");
    }

    private static async Task<(int Status, string Json)> AwaitResponseAsync(Task task)
    {
        await task;
        var response = task.GetType().GetProperty("Result")!.GetValue(task)!;
        return ((int)ResponseType.GetProperty("StatusCode")!.GetValue(response)!, (string)ResponseType.GetProperty("Json")!.GetValue(response)!);
    }
}
