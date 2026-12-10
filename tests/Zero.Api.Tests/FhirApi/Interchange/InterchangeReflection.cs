using System.Collections;
using System.Reflection;
using Hl7.Fhir.Serialization;

namespace Zero.Api.Tests.FhirApi.Interchange;

/// <summary>
/// #307（FHIR / JP Core の往復変換。リスクA）の受入試験が、まだない型（設計メモ docs/specs/fhir-interchange.md v0.3、ADR-0040）を
/// 名前で引いて使うための部品。実装より先に書いた試験なので、型を直接参照すると試験の部品全体がコンパイルできなくなる（#308 の FhirReadReflection と同じ形）。
/// 実装が入ったら、直接の参照に置き換えてよい（確かめる中身は変えない）。
///
/// 設計メモの名前のまま引くもの：
/// - Kernel：<c>Zero.Kernel.Fhir.ZeroFhirCanonical</c>（4.2。const <c>Base</c> と <c>Sid</c>・<c>NamingSystem</c>・<c>CodeSystem</c>・<c>StructureDefinition</c>）、
///   <c>ZeroFhirNamespaces.DemographicsChangeKind</c>・<c>ZeroFhirNamespaces.IdentityLinkSuspicion</c>（4.2 の表）。
/// - Patients：<c>Zero.Modules.Patients.IFhirInterchangePatientReads</c>・<c>PatientInterchangeSnapshot</c> などの record（4.4）、<c>AddPatientsFhirInterchange</c>。
/// - Records：<c>Zero.Modules.Records.IFhirInterchangeRecordReads</c>・<c>RecordInterchangeSnapshot</c> などの record（4.4）、<c>AddRecordsFhirInterchange</c>。
/// - FhirApi：名前空間 <c>Zero.Modules.FhirApi.Interchange</c> の <c>FhirInterchangeReader.Read(string)</c>（8節）、<c>FhirExport</c>（6節）、
///   <c>OwnDefinitions.Load()</c>（4.3）、<c>FhirInterchangeConstants.ProvenanceIdNamespace</c>・<c>SoapContentType</c>（5.3）、<c>ToJpClinsPatient</c>（5.5）。
///
/// 設計メモが決めていなくて推測した点（食い違えば、ここだけを直す。PR 本文にも書いた）：
/// X1 型は internal でもよい（反射で引く）。公開の読みの口の型だけは public（4.4）。
/// X2 <c>FhirInterchangeReader.Read(string)</c> は静的か、引数なしで作れる型のインスタンスのメソッド。戻りは1つのオブジェクトで、
///    (a) 名前に Problem を含む列挙のプロパティ（問題の一覧。空なら成功）、(b) 型が PatientInterchangeSnapshot のプロパティ（成功のとき非 null）、
///    (c) 要素の型が RecordInterchangeSnapshot の列挙のプロパティ、を持つ。問題の1件は文字列・数のプロパティ（項目の番号・FHIR の場所・規則の符号）を持つ。
///    「どの規則で拒んだか」は、問題の1件のすべての文字列のプロパティをつないだ文字列に、FHIR の場所の断片（例 <c>postalCode</c>）が現れるかで照らす
///    （規則の符号の値は設計メモが決めていないため）。
/// X3 <c>ToJpClinsPatient</c> は Interchange の名前空間の型の静的メソッドで、引数は PatientInterchangeSnapshot 1つ（ほかに CancellationToken などはない）。
///    戻りは、成功なら Hl7.Fhir.Model.Patient か JSON の文字列を持ち、分け目がないときは <c>name-parts-missing</c> の符号を持つオブジェクト
///    （戻りのオブジェクトのどこかの文字列のプロパティ・文字列そのもの・例外の文言のいずれか）。
/// X4 <c>PatientNameParts</c>（ADR-0029。まだない）は Patients の型で、位置引数 (string Family, string Given) の record。
/// X6 患者ごとの Bundle を作る変換は、Interchange の名前空間の型の静的メソッドで、引数に PatientInterchangeSnapshot と RecordInterchangeSnapshot の列（IReadOnlyList か IEnumerable）を取る
///    ものがちょうど1つある（ほかの引数は DateTimeOffset（Bundle.timestamp）か、既定値のある引数だけ）。戻りは Hl7.Fhir.Model.Bundle か JSON の文字列。
///    分け目のある患者（T-P6）は、分け目の列がまだ DB にない間（4.4）製品の API で作れないので、この変換を直接呼んで確かめる。
/// X5 スナップショットの値の型（PatientId・StaffId・RecordId など）は ToString() で Guid の文字列を返す（Kernel の既存の ID の型と同じ）。
///    enum（DemographicsChangeKind・Sex・ClinicalRecordType）は、名前を小文字にして下線を除いた形で DB の符号と比べる。
/// </summary>
internal static class InterchangeReflection
{
    public const string KernelAssembly = "Zero.Kernel";
    public const string PatientsAssembly = "Zero.Modules.Patients";
    public const string RecordsAssembly = "Zero.Modules.Records";
    public const string FhirApiAssembly = "Zero.Modules.FhirApi";
    public const string InterchangeNamespace = "Zero.Modules.FhirApi.Interchange";

    public static Type Find(string fullName, string assembly) =>
        Type.GetType($"{fullName}, {assembly}", throwOnError: false)
        ?? throw new InvalidOperationException($"#307 の実装前：型 {fullName}（{assembly}）がまだない");

    /// <summary>名前空間 Interchange（とその下）の型を、短い名前で探す。</summary>
    public static Type FindInterchange(string name)
    {
        var assembly = Assembly.Load(FhirApiAssembly);
        return assembly.GetTypes().SingleOrDefault(t => t.Name == name && (t.Namespace?.StartsWith(InterchangeNamespace, StringComparison.Ordinal) ?? false))
               ?? throw new InvalidOperationException($"#307 の実装前：{InterchangeNamespace} に型 {name} がまだない");
    }

    public static Type CanonicalType => Find("Zero.Kernel.Fhir.ZeroFhirCanonical", KernelAssembly);

    public static Type NamespacesType => Find("Zero.Kernel.Fhir.ZeroFhirNamespaces", KernelAssembly);

    public static Type PatientReadsType => Find("Zero.Modules.Patients.IFhirInterchangePatientReads", PatientsAssembly);

    public static Type RecordReadsType => Find("Zero.Modules.Records.IFhirInterchangeRecordReads", RecordsAssembly);

    public static Type PatientSnapshotType => Find("Zero.Modules.Patients.PatientInterchangeSnapshot", PatientsAssembly);

    public static Type DemographicsVersionSnapshotType => Find("Zero.Modules.Patients.DemographicsVersionSnapshot", PatientsAssembly);

    public static Type RecordSnapshotType => Find("Zero.Modules.Records.RecordInterchangeSnapshot", RecordsAssembly);

    public static Type NamePartsType => Find("Zero.Modules.Patients.PatientNameParts", PatientsAssembly);

    /// <summary>ZeroFhirCanonical.Base（正規URLの正本。4.2）。</summary>
    public static string Base => ConstOf(CanonicalType, "Base");

    public static string Sid(string name) => Call(CanonicalType, "Sid", name);

    public static string CodeSystem(string name) => Call(CanonicalType, "CodeSystem", name);

    public static string StructureDefinition(string name) => Call(CanonicalType, "StructureDefinition", name);

    public static string NamingSystem(string name) => Call(CanonicalType, "NamingSystem", name);

    /// <summary>版の種類のコード体系（4.2 の表の新しい行）。</summary>
    public static string ChangeKindSystem => ConstOf(NamespacesType, "DemographicsChangeKind");

    /// <summary>同一人物の疑いの印の拡張（4.2 の表の新しい行）。</summary>
    public static string SuspicionExtension => ConstOf(NamespacesType, "IdentityLinkSuspicion");

    public static string ConstOf(Type type, string name) =>
        (string?)(type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null)
                  ?? type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null))
        ?? throw new InvalidOperationException($"#307 の実装前：{type.FullName}.{name} がまだない");

    private static string Call(Type type, string method, string argument) =>
        (string?)(type.GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(string)])
                  ?? throw new InvalidOperationException($"#307 の実装前：{type.FullName}.{method}(string) がまだない")).Invoke(null, [argument])
        ?? throw new InvalidOperationException($"{type.FullName}.{method} が null を返した");

    // ---- 読み直し（8節） ----

    /// <summary>読み直しの結果。Rejected なら Problems に1件以上あり、Patient は null。</summary>
    internal sealed record ReadResult(object? Patient, IReadOnlyList<object> Records, IReadOnlyList<string> Problems)
    {
        public bool Rejected => Problems.Count > 0;
    }

    /// <summary>FhirInterchangeReader.Read(bundleJson) を呼ぶ（推測 X2）。読み直しが例外を外に投げたら、それ自体が 8節に反するので試験を落とす。</summary>
    public static ReadResult Read(string bundleJson)
    {
        var reader = FindInterchange("FhirInterchangeReader");
        var method = reader.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)
                         .SingleOrDefault(m => m.Name == "Read" && m.GetParameters() is [{ ParameterType: var p }] && p == typeof(string))
                     ?? throw new InvalidOperationException("#307 の実装前：FhirInterchangeReader.Read(string) がまだない");
        var target = method.IsStatic ? null : Activator.CreateInstance(reader, nonPublic: true);
        object result;
        try
        {
            result = method.Invoke(target, [bundleJson])!;
        }
        catch (TargetInvocationException ex)
        {
            throw new Xunit.Sdk.XunitException($"読み直しが例外を外に投げた（8節：例外は規則の符号に直して問題の一覧に入れる）：{ex.InnerException?.GetType().Name}");
        }

        var props = result.GetType().GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        var problemsProp = props.Single(p => p.Name.Contains("Problem", StringComparison.Ordinal) && typeof(IEnumerable).IsAssignableFrom(p.PropertyType) && p.PropertyType != typeof(string));
        var patientProp = props.Single(p => StripNullable(p.PropertyType) == PatientSnapshotType);
        var recordsProp = props.Single(p => p.PropertyType != typeof(string) && typeof(IEnumerable).IsAssignableFrom(p.PropertyType)
                                            && p.PropertyType.IsGenericType && p.PropertyType.GetGenericArguments()[0] == RecordSnapshotType);
        var problems = ((IEnumerable?)problemsProp.GetValue(result) ?? Array.Empty<object>()).Cast<object>().Select(ProblemText).ToList();
        var records = ((IEnumerable?)recordsProp.GetValue(result) ?? Array.Empty<object>()).Cast<object>().ToList();
        return new ReadResult(patientProp.GetValue(result), records, problems);
    }

    /// <summary>問題の1件の、文字列・数のプロパティをつないだもの（推測 X2）。</summary>
    private static string ProblemText(object problem) =>
        problem is string s
            ? s
            : string.Join(" | ", problem.GetType().GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Where(p => p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract")
                .Select(p => $"{p.Name}={p.GetValue(problem)}"));

    private static Type StripNullable(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    // ---- スナップショットの読み（推測 X5） ----

    public static object? Get(object target, string property) =>
        (target.GetType().GetProperty(property, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
         ?? throw new InvalidOperationException($"{target.GetType().Name}.{property} がない（設計メモ 4.4 の名前）")).GetValue(target);

    public static string? Str(object target, string property) => Get(target, property)?.ToString();

    public static List<object> List(object target, string property) => ((IEnumerable)Get(target, property)!).Cast<object>().ToList();

    /// <summary>enum の値を DB の符号の形にそろえる（ContactUpdate → contactupdate、contact_update → contactupdate）。</summary>
    public static string Code(object? value) => (value?.ToString() ?? "").Replace("_", "", StringComparison.Ordinal).ToLowerInvariant();

    // ---- 患者ごとの Bundle の変換（推測 X6） ----

    public static string ToBundleJson(object patientSnapshot, IReadOnlyList<object> records)
    {
        var candidates = Assembly.Load(FhirApiAssembly).GetTypes()
            .Where(t => t.Namespace?.StartsWith(InterchangeNamespace, StringComparison.Ordinal) ?? false)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            .Where(m => m.GetParameters().Any(p => p.ParameterType == PatientSnapshotType)
                        && m.GetParameters().Any(p => p.ParameterType.IsGenericType && p.ParameterType.GetGenericArguments()[0] == RecordSnapshotType)
                        && (m.ReturnType == typeof(string) || typeof(Hl7.Fhir.Model.Bundle).IsAssignableFrom(m.ReturnType)))
            .ToList();
        var method = candidates.Count == 1 ? candidates[0] : throw new InvalidOperationException($"#307 の実装前：患者ごとの Bundle の変換が {candidates.Count} 個（推測 X6）");
        var listType = typeof(List<>).MakeGenericType(RecordSnapshotType);
        var list = (IList)Activator.CreateInstance(listType)!;
        foreach (var r in records) list.Add(r);
        var args = method.GetParameters().Select(p =>
            p.ParameterType == PatientSnapshotType ? patientSnapshot
            : p.ParameterType.IsGenericType && p.ParameterType.GetGenericArguments()[0] == RecordSnapshotType ? list
            : p.ParameterType == typeof(DateTimeOffset) ? new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero)
            : p.HasDefaultValue ? p.DefaultValue
            : throw new InvalidOperationException($"変換の引数 {p.Name} を埋められない（推測 X6）")).ToArray();
        var result = method.Invoke(null, args);
        return result switch
        {
            string json => json,
            Hl7.Fhir.Model.Resource resource => ToJson(resource),
            _ => throw new InvalidOperationException("変換の戻りが Bundle でも文字列でもない（推測 X6）"),
        };
    }

    // ---- JP-CLINS 向け（5.5） ----

    /// <summary>ToJpClinsPatient(snapshot) を呼ぶ（推測 X3）。戻りの JSON（成功のとき）か、拒んだ符号を含む文字列を返す。</summary>
    public static (string? PatientJson, string Diagnostics) ToJpClinsPatient(object snapshot)
    {
        var method = Assembly.Load(FhirApiAssembly).GetTypes()
                         .Where(t => t.Namespace?.StartsWith(InterchangeNamespace, StringComparison.Ordinal) ?? false)
                         .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                         .SingleOrDefault(m => m.Name == "ToJpClinsPatient" && m.GetParameters().Length == 1)
                     ?? throw new InvalidOperationException("#307 の実装前：ToJpClinsPatient がまだない");
        object? result;
        try
        {
            result = method.Invoke(null, [snapshot]);
        }
        catch (TargetInvocationException ex)
        {
            return (null, ex.InnerException?.Message ?? "");
        }

        return Describe(result);
    }

    private static (string? PatientJson, string Diagnostics) Describe(object? result)
    {
        switch (result)
        {
            case null:
                return (null, "");
            case string text:
                return text.TrimStart().StartsWith('{') ? (text, "") : (null, text);
            case Hl7.Fhir.Model.Resource resource:
                return (ToJson(resource), "");
        }

        string? json = null;
        var diagnostics = new List<string>();
        foreach (var property in result.GetType().GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || property.Name == "EqualityContract") continue;
            var value = property.GetValue(result);
            switch (value)
            {
                case Hl7.Fhir.Model.Resource resource:
                    json = ToJson(resource);
                    break;
                case string s when s.TrimStart().StartsWith('{'):
                    json = s;
                    break;
                case not null:
                    diagnostics.Add(value.ToString() ?? "");
                    if (value is IEnumerable items and not string) diagnostics.AddRange(items.Cast<object>().Select(i => i?.ToString() ?? ""));
                    break;
            }
        }

        return (json, string.Join(" | ", diagnostics));
    }

    private static string ToJson(Hl7.Fhir.Model.Resource resource) =>
        System.Text.Json.JsonSerializer.Serialize(resource, new System.Text.Json.JsonSerializerOptions().ForFhir(Hl7.Fhir.Model.ModelInfo.ModelInspector));

    /// <summary>
    /// 読み直した患者のスナップショットの、今の版（最後の版）の氏名とカナの分け目を差し替えた新しいスナップショットを作る（T-L1・T-P6 の分け目のある患者）。
    /// 分け目の列がまだ DB にない間（4.4）、製品の API では分け目のある患者を作れないため。record の位置引数のコンストラクタを、プロパティの値で呼び直す。
    /// </summary>
    public static object WithNameParts(object patientSnapshot, (string Family, string Given)? name, (string Family, string Given)? kana)
    {
        var versions = List(patientSnapshot, "Versions");
        var rebuilt = versions.Select((v, i) => i == versions.Count - 1 ? Rebuild(v, new Dictionary<string, object?>
        {
            ["NameParts"] = name is { } n ? NewNameParts(n.Family, n.Given) : null,
            ["NameKanaParts"] = kana is { } k ? NewNameParts(k.Family, k.Given) : null,
        }) : v).ToList();
        var listType = typeof(List<>).MakeGenericType(DemographicsVersionSnapshotType);
        var list = (IList)Activator.CreateInstance(listType)!;
        foreach (var v in rebuilt) list.Add(v);
        return Rebuild(patientSnapshot, new Dictionary<string, object?> { ["Versions"] = list });
    }

    private static object NewNameParts(string family, string given) =>
        Activator.CreateInstance(NamePartsType, family, given) ?? throw new InvalidOperationException("PatientNameParts を作れない（推測 X4）");

    /// <summary>位置引数の record を、一部の値だけ差し替えて作り直す。</summary>
    public static object Rebuild(object record, IReadOnlyDictionary<string, object?> replace)
    {
        var type = record.GetType();
        var ctor = type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Where(c => c.GetParameters().Length > 0 && !(c.GetParameters() is [{ ParameterType: var only }] && only == type))
            .OrderByDescending(c => c.GetParameters().Length).First();
        var args = ctor.GetParameters().Select(p =>
        {
            var name = char.ToUpperInvariant(p.Name![0]) + p.Name[1..];
            return replace.TryGetValue(name, out var v) ? v : Get(record, name);
        }).ToArray();
        return ctor.Invoke(args);
    }
}
