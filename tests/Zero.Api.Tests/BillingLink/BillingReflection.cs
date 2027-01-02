using System.Reflection;
using Zero.Kernel.Identifiers;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 会計連携（#246、リスクA）の受入試験で、まだ存在しない型（BillingLink の公開の型、模擬の相手 Zero.ReceiptSystem.Mock）を、
/// 名前で探して使うための道具。実装より先に書いたので、試験のプロジェクトは両方を参照せず、反射で使う
/// （参照すると、実装がない間はビルドが通らず、他の試験まで巻き添えになる。#244・#245 も同じ方針）。
/// 設計メモ docs/specs/billing-link.md 4.2・10.1・10.3 の名前に合わせる。設計メモが決めていない点（推測）：
/// - 型の名前空間（名前だけで探す）、値の型の作り方（<c>TryParse</c>・<c>Parse</c>・<c>From</c>・文字列か Guid を受ける構築子のどれか）。
/// - 結果の型の項目名（型で探す：ExternalVisitRef 型の項目、ReceiptErrorCode 型の項目、UnknownCause 型の項目）。
/// - 受け取った来院（<c>Received</c> の要素）の項目名（値で照らす：項目名に頼らず、項目の値の集まりに期待する値があるかを見る）。
/// 実装のとき食い違えば、設計メモか試験のどちらかを直す。
/// </summary>
public static class BillingReflection
{
    private static readonly string[] AssemblyNames = ["Zero.Modules.BillingLink", "Zero.ReceiptSystem.Mock"];

    private static IEnumerable<Assembly> Candidates()
    {
        foreach (var name in AssemblyNames)
        {
            Assembly? loaded = null;
            try { loaded = Assembly.Load(name); } catch (Exception ex) when (ex is FileNotFoundException or FileLoadException) { }
            if (loaded is not null) yield return loaded;
        }

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name?.StartsWith("Zero.", StringComparison.Ordinal) == true))
            yield return assembly;
    }

    /// <summary>名前（名前空間なし。入れ子の型も可）で公開の型を探す。なければ実装がないとして試験を落とす。</summary>
    public static Type Find(string name)
    {
        foreach (var assembly in Candidates().Distinct())
        {
            Type[] types;
            try { types = assembly.GetTypes(); } catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t is not null).ToArray()!; }
            var hit = types.FirstOrDefault(t => t.Name == name && (t.IsPublic || t.IsNestedPublic));
            if (hit is not null) return hit;
        }

        throw new Xunit.Sdk.XunitException($"公開の型 {name} がまだない（会計連携の実装の前の受入試験。設計メモ billing-link.md 4.2・10.1）。");
    }

    public static bool Exists(string name)
    {
        try { Find(name); return true; } catch (Xunit.Sdk.XunitException) { return false; }
    }

    /// <summary>文字列から値の型を作る。作れなければ null（形に合わない値）。</summary>
    public static object? TryMake(Type type, string text)
    {
        var tryParse = type.GetMethod("TryParse", BindingFlags.Public | BindingFlags.Static, null, [typeof(string), type.MakeByRefType()], null);
        if (tryParse is not null)
        {
            var args = new object?[] { text, null };
            return (bool)tryParse.Invoke(null, args)! ? args[1] : null;
        }

        try
        {
            var parse = type.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, null, [typeof(string)], null);
            if (parse is not null) return parse.Invoke(null, [text]);
            var ctor = type.GetConstructor([typeof(string)]);
            if (ctor is not null) return ctor.Invoke([text]);
        }
        catch (TargetInvocationException)
        {
            return null; // 形に合わない値を値の型が拒んだ
        }

        throw new Xunit.Sdk.XunitException($"{type.Name} を文字列から作る口（TryParse・Parse・文字列の構築子）が見つからない。");
    }

    public static object Make(Type type, string text) =>
        TryMake(type, text) ?? throw new Xunit.Sdk.XunitException($"{type.Name} が試験の値 '{text}' を拒んだ（形は設計メモ 4.2 のとおりのはず）。");

    /// <summary>
    /// 相手の患者の識別情報（<c>ReceiptPatientIdentity</c>）を作る。性別は #1636 の A で足される（orca-adapter.md 4.1）ので、項目があれば入れ、なければ入れない。
    /// <paramref name="sex"/> は <c>male</c>・<c>female</c>・null（相手が返さない）。項目がない版に性別を渡したら、実装がないとして落とす。
    /// </summary>
    public static object Identity(string? kana, DateOnly? birth, string? sex = null, Type? type = null)
    {
        type ??= Find("ReceiptPatientIdentity");
        var ctor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var hasSex = false;
        var args = ctor.GetParameters().Select(p =>
        {
            var t = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;
            if (t == typeof(string)) return kana;
            if (t == typeof(DateOnly)) return (object?)birth;
            if (t.Name != "ReceiptSex") throw new Xunit.Sdk.XunitException($"ReceiptPatientIdentity の引数 {t.Name} を作れない。");
            hasSex = true;
            if (sex is null) return null;
            var name = sex == "male" ? "Male" : "Female";
            return t.IsEnum ? Enum.Parse(t, name)
                : t.GetProperty(name, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) ?? t.GetField(name, BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        }).ToArray();
        if (sex is not null && !hasSex) throw new Xunit.Sdk.XunitException("ReceiptPatientIdentity に性別（ReceiptSex）がまだない（orca-adapter.md 4.1）。");
        return ctor.Invoke(args);
    }

    /// <summary>Guid から識別子の型を作る（<c>From</c> か Guid を受ける構築子）。</summary>
    public static object MakeId(Type type, Guid value)
    {
        var from = type.GetMethod("From", BindingFlags.Public | BindingFlags.Static, null, [typeof(Guid)], null);
        if (from is not null) return from.Invoke(null, [value])!;
        var ctor = type.GetConstructor([typeof(Guid)]) ?? throw new Xunit.Sdk.XunitException($"{type.Name} を Guid から作る口が見つからない。");
        return ctor.Invoke([value]);
    }

    /// <summary>値の型・識別子の中身（<c>Value</c>）を文字列にする。<c>ToString()</c> は伏せられている（設計メモ 9節）ので使わない。</summary>
    public static string? Flat(object? value)
    {
        if (value is null) return null;
        if (value is DateOnly date) return date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        if (value is Guid guid) return guid.ToString("D");
        if (value is string text) return text;
        if (value is Enum or int or long or bool) return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        var inner = value.GetType().GetProperty("Value", BindingFlags.Public | BindingFlags.Instance);
        if (inner is not null) return Flat(inner.GetValue(value));
        return null;
    }

    /// <summary>公開の項目の値を、値の型の中身まで開いた文字列の集まりにする（項目名に頼らない照らし方のため）。</summary>
    public static IReadOnlyList<string> FlatValues(object item) =>
        item.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0)
            .Select(p => Flat(p.GetValue(item)))
            .Where(v => v is not null)
            .Select(v => v!)
            .ToList();
}

/// <summary>結果（送信・照会）を、種類の名前と、符号・相手の識別子・不明の原因に開いたもの。</summary>
public sealed record Outcome(string Kind, string? VisitRef, string? ErrorCode, string? Cause, string ToStringText)
{
    public bool IsAccepted => Kind == "Accepted";
    public bool IsFound => Kind == "Found";

    public static Outcome From(object outcome)
    {
        string? visitRef = null, errorCode = null, cause = null;
        foreach (var p in outcome.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0))
        {
            var value = p.GetValue(outcome);
            if (p.PropertyType.Name == "ExternalVisitRef") visitRef = BillingReflection.Flat(value);
            else if (p.PropertyType.Name == "ReceiptErrorCode") errorCode = BillingReflection.Flat(value);
            else if (p.PropertyType.Name == "UnknownCause") cause = value?.ToString();
            else if (Nullable.GetUnderlyingType(p.PropertyType)?.Name == "ReceiptErrorCode") errorCode = BillingReflection.Flat(value);
        }

        return new Outcome(outcome.GetType().Name, visitRef, errorCode, cause, outcome.ToString() ?? "");
    }

    public override string ToString() => $"{Kind}(ref={VisitRef}, code={ErrorCode}, cause={Cause})";
}

/// <summary>部品の口（IReceiptSystemAdapter）を、反射で呼ぶ包み。</summary>
public sealed class AdapterHandle(object adapter)
{
    public object Adapter { get; } = adapter;

    private static Type Submission => BillingReflection.Find("ReceiptVisitSubmission");
    private static Type Query => BillingReflection.Find("ReceiptVisitQuery");

    /// <summary>設計メモ 4.2 の位置引数の並びのとおりに ReceiptVisitSubmission を作る。</summary>
    public static object MakeSubmission(
        Guid tenant, string patient, DateOnly serviceDate, string department, string visitKind = "First", int recordCount = 1,
        Guid? submissionId = null, int attemptNumber = 1, Guid? encounter = null, Guid? physician = null)
    {
        var ctor = Submission.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var args = ctor.GetParameters().Select(p => p.ParameterType.Name switch
        {
            "TenantId" => (object)new TenantId(tenant),
            "BillingSubmissionId" => BillingReflection.MakeId(p.ParameterType, submissionId ?? Guid.NewGuid()),
            "Int32" => p.Name?.Contains("Attempt", StringComparison.OrdinalIgnoreCase) == true ? attemptNumber : recordCount,
            "EncounterId" => BillingReflection.MakeId(p.ParameterType, encounter ?? Guid.NewGuid()),
            "ExternalPatientNumber" => BillingReflection.Make(p.ParameterType, patient),
            "DateOnly" => serviceDate,
            "ReceiptDepartmentCode" => BillingReflection.Make(p.ParameterType, department),
            "StaffId" => BillingReflection.MakeId(p.ParameterType, physician ?? Guid.NewGuid()),
            "TimeOnly" => new TimeOnly(9, 15, 0), // VisitTime（#427。受付時刻）
            "ReceiptPhysicianCode" => BillingReflection.Make(p.ParameterType, "D0001"), // 医師コード（#427。M3 は必ず持つ）
            "ReceiptVisitKind" => Enum.Parse(p.ParameterType, visitKind),
            _ => throw new Xunit.Sdk.XunitException($"ReceiptVisitSubmission の引数 {p.ParameterType.Name} を作れない（設計メモ 4.2 の並びと違う）。"),
        }).ToArray();
        return ctor.Invoke(args);
    }

    public static object MakeQuery(Guid tenant, string patient, DateOnly serviceDate, string department)
    {
        var ctor = Query.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var args = ctor.GetParameters().Select(p => p.ParameterType.Name switch
        {
            "TenantId" => (object?)new TenantId(tenant),
            "ExternalPatientNumber" => BillingReflection.Make(p.ParameterType, patient),
            "DateOnly" => serviceDate,
            "ReceiptDepartmentCode" => BillingReflection.Make(p.ParameterType, department),
            "TimeOnly" => new TimeOnly(9, 15, 0), // VisitTime（#428。送信の受付時刻と同じ値）
            _ when Nullable.GetUnderlyingType(p.ParameterType)?.Name == "ExternalVisitRef" => null, // KnownRef（#428。鍵で探す）
            _ => throw new Xunit.Sdk.XunitException($"ReceiptVisitQuery の引数 {p.ParameterType.Name} を作れない（設計メモ 4.2 の並びと違う）。"),
        }).ToArray();
        return ctor.Invoke(args);
    }

    public Task<Outcome> SubmitAsync(Guid tenant, string patient, DateOnly date, string department, CancellationToken ct,
        string visitKind = "First", int recordCount = 1, int attemptNumber = 1, Guid? encounter = null, Guid? physician = null) =>
        CallAsync("SubmitVisitAsync", MakeSubmission(tenant, patient, date, department, visitKind, recordCount, null, attemptNumber, encounter, physician), ct);

    public Task<Outcome> FindAsync(Guid tenant, string patient, DateOnly date, string department, CancellationToken ct) =>
        CallAsync("FindVisitAsync", MakeQuery(tenant, patient, date, department), ct);

    private async Task<Outcome> CallAsync(string method, object argument, CancellationToken ct)
    {
        var info = Adapter.GetType().GetMethod(method) ?? throw new Xunit.Sdk.XunitException($"部品に {method} がない（設計メモ 7.4）。");
        Task task;
        try
        {
            task = (Task)info.Invoke(Adapter, [argument, ct])!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); // 口が同期的に投げた例外は、そのまま見せる
            throw;
        }

        await task;
        return Outcome.From(task.GetType().GetProperty("Result")!.GetValue(task)!);
    }
}
