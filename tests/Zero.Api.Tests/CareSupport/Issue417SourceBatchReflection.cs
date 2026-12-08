using System.Collections;
using System.Reflection;
using Zero.CareSupport.Core;
using Zero.CareSupport.Fhir;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// #417（順2。docs/specs/fhir-read-batch.md v0.2 の 5.2・8.4）の受入試験が、まだない連携元の束の読み
/// <c>IClinicalSource.FindPatientsAsync(IReadOnlyList&lt;SourcePatientKey&gt;, CancellationToken)</c>・
/// <c>IClinicalSource.ReadHistoriesAsync(IReadOnlyList&lt;SourcePatientHandle&gt;, DateOnly, CancellationToken)</c> を名前で引いて呼ぶための部品。
/// 実装より先に書いた試験なので、メソッドと結果の型を直接参照すると試験の部品全体がコンパイルできなくなる（FhirBatchReflection と同じ事情）。
/// 結果の型の名前は実装で変えてよい（5.2）ので、型の名前では引かず、項目の名前（Key・Lookup・Patient・Appointments・Encounters）と、
/// 履歴の型が「Malformed」という名前の入れ子の型かどうかだけを見る。
/// </summary>
internal static class Issue417SourceBatchReflection
{
    /// <summary>束の患者の引きの結果1つ（答えた鍵と、1件の読みと同じ形の結果）。</summary>
    public sealed record KeyedLookup(SourcePatientKey Key, SourcePatientLookup Lookup, object Raw);

    /// <summary>束の履歴の読みの結果1つ（答えた患者と、読めたときの予定・受診。形の崩れなら Malformed）。</summary>
    public sealed record History(SourcePatientHandle Patient, bool Malformed, IReadOnlyList<AppointmentFact> Appointments, IReadOnlyList<EncounterFact> Encounters, object Raw);

    public static MethodInfo FindPatientsMethod =>
        typeof(IClinicalSource).GetMethods().SingleOrDefault(m => m.Name == "FindPatientsAsync" && m.GetParameters().Length == 2)
        ?? throw new InvalidOperationException("#417 の実装前：IClinicalSource.FindPatientsAsync（束の患者の引き）がまだない");

    public static MethodInfo ReadHistoriesMethod =>
        typeof(IClinicalSource).GetMethods().SingleOrDefault(m => m.Name == "ReadHistoriesAsync" && m.GetParameters().Length == 3)
        ?? throw new InvalidOperationException("#417 の実装前：IClinicalSource.ReadHistoriesAsync（束の履歴の読み）がまだない");

    public static async Task<List<KeyedLookup>> FindPatientsAsync(IClinicalSource source, IReadOnlyList<SourcePatientKey> keys, CancellationToken ct)
    {
        var results = await InvokeListAsync(FindPatientsMethod, source, [keys, ct]);
        return results.Select(ToKeyedLookup).ToList();
    }

    public static async Task<List<History>> ReadHistoriesAsync(IClinicalSource source, IReadOnlyList<SourcePatientHandle> patients, DateOnly since, CancellationToken ct)
    {
        var results = await InvokeListAsync(ReadHistoriesMethod, source, [patients, since, ct]);
        return results.Select(ToHistory).ToList();
    }

    public static KeyedLookup ToKeyedLookup(object raw) =>
        new((SourcePatientKey)Property(raw, "Key"), (SourcePatientLookup)Property(raw, "Lookup"), raw);

    public static History ToHistory(object raw)
    {
        var patient = (SourcePatientHandle)Property(raw, "Patient");
        if (raw.GetType().Name == "Malformed")
        {
            return new History(patient, true, [], [], raw);
        }

        return new History(
            patient, false,
            (IReadOnlyList<AppointmentFact>)Property(raw, "Appointments"),
            (IReadOnlyList<EncounterFact>)Property(raw, "Encounters"),
            raw);
    }

    /// <summary>
    /// 結果の record の1つの項目だけを差し替えた複製（T-BB8 の試験用の連携元が「答えた相手」を偽るため）。
    /// 主コンストラクタの引数の名前が項目の名前と同じ（C# の record の決まり）ことに頼る。
    /// </summary>
    public static object With(object raw, string property, object value)
    {
        var type = raw.GetType();
        var ctor = type.GetConstructors()
            .Where(c => c.GetParameters().All(p => type.GetProperty(p.Name!) is not null))
            .OrderByDescending(c => c.GetParameters().Length)
            .First();
        var args = ctor.GetParameters().Select(p => p.Name == property ? value : type.GetProperty(p.Name!)!.GetValue(raw)).ToArray();
        return ctor.Invoke(args);
    }

    /// <summary>
    /// 束の読みの Task&lt;IReadOnlyList&lt;T&gt;&gt; を受け、結果の並びを change で変えた同じ型の Task を返す（T-BB8 の試験用の連携元）。
    /// </summary>
    public static object TamperTask(object task, Type elementType, Func<List<object>, List<object>> change)
    {
        var method = typeof(Issue417SourceBatchReflection).GetMethod(nameof(TamperAsync), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(elementType);
        return method.Invoke(null, [task, change])!;
    }

    private static async Task<IReadOnlyList<T>> TamperAsync<T>(Task<IReadOnlyList<T>> task, Func<List<object>, List<object>> change)
    {
        var original = await task;
        return change(original.Cast<object>().ToList()).Cast<T>().ToList();
    }

    private static object Property(object raw, string name) =>
        raw.GetType().GetProperty(name)?.GetValue(raw) ?? throw new Xunit.Sdk.XunitException($"束の結果の型 {raw.GetType().Name} に項目 {name} がない（設計メモ 5.2：束の結果は答えた相手を持つ）");

    private static async Task<List<object>> InvokeListAsync(MethodInfo method, object target, object?[] args)
    {
        Task task;
        try
        {
            task = (Task)method.Invoke(target, args)!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }

        await task;
        var result = (IEnumerable)task.GetType().GetProperty("Result")!.GetValue(task)!;
        return result.Cast<object>().ToList();
    }
}
