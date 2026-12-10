using System.Reflection;
using System.Reflection.Emit;

namespace Zero.Api.Tests.FhirApi.Interchange;

/// <summary>
/// 型が「外形」（コンストラクタの引数・フィールド・プロパティ・メソッドの引数と戻り値・基底の型と実装する口）と
/// 「メソッドの本体」（すべてのメソッド・コンストラクタ・静的コンストラクタの IL）で参照する型を集める（設計メモ fhir-interchange.md 4.1 の T-U3）。
/// 本体は標準の <see cref="MethodBody.GetILAsByteArray"/> で命令を読み、型・メソッド・フィールドを指す命令の指す先を <see cref="Module.ResolveMember(int, Type[], Type[])"/> で引き、
/// その宣言の型・戻りと引数の型・フィールドの型・総称メソッドの型引数（GetRequiredService&lt;T&gt; の T）を、総称型の引数・配列・参照の要素の中まで辿る。
/// 命令の表は <see cref="OpCodes"/> から作る。依存部品は足さない。
/// <see cref="ExcludedOpCodes"/> は、壊して確かめる (g5)（命令の表から call を抜くと対照 (e) が落ちる）のための口で、普段は空。
/// </summary>
internal static class IlReferenceScanner
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>壊して確かめるときだけ使う（命令の表から外す命令）。</summary>
    public static readonly HashSet<short> ExcludedOpCodes = [];

    private static readonly Dictionary<short, OpCode> Table = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!)
        .GroupBy(o => o.Value).ToDictionary(g => g.Key, g => g.First());

    /// <summary>入れ子の型は、いちばん外の型の名前空間に数える（非同期の状態機械・ラムダの型を含む。4.1）。</summary>
    public static string NamespaceOf(Type type)
    {
        while (type.DeclaringType is not null) type = type.DeclaringType;
        return type.Namespace ?? "";
    }

    public static bool IsInNamespace(Type type, string ns)
    {
        var actual = NamespaceOf(type);
        return actual == ns || actual.StartsWith(ns + ".", StringComparison.Ordinal);
    }

    /// <summary>外形で参照する型。</summary>
    public static HashSet<Type> ShapeReferences(Type type)
    {
        var found = new HashSet<Type>();
        if (type.BaseType is { } baseType) Add(found, baseType);
        foreach (var i in type.GetInterfaces()) Add(found, i);
        foreach (var field in type.GetFields(All)) Add(found, field.FieldType);
        foreach (var property in type.GetProperties(All)) Add(found, property.PropertyType);
        foreach (var ctor in type.GetConstructors(All))
            foreach (var p in ctor.GetParameters()) Add(found, p.ParameterType);
        foreach (var method in type.GetMethods(All))
        {
            Add(found, method.ReturnType);
            foreach (var p in method.GetParameters()) Add(found, p.ParameterType);
            if (method.IsGenericMethodDefinition)
                foreach (var g in method.GetGenericArguments())
                    foreach (var c in g.GetGenericParameterConstraints()) Add(found, c);
        }

        return found;
    }

    /// <summary>メソッドの本体（IL）で参照する型と、呼ぶ・指すメソッド。</summary>
    public static (HashSet<Type> Types, HashSet<MethodBase> Methods) BodyReferences(Type type)
    {
        var types = new HashSet<Type>();
        var methods = new HashSet<MethodBase>();
        IEnumerable<MethodBase> bodies = type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All));
        foreach (var method in bodies)
        {
            MethodBody? body;
            try
            {
                body = method.GetMethodBody();
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
            {
                continue;
            }

            if (body is null) continue;
            foreach (var local in body.LocalVariables) Add(types, local.LocalType);
            var il = body.GetILAsByteArray();
            if (il is null) continue;
            var typeArgs = type.IsGenericType ? type.GetGenericArguments() : null;
            var methodArgs = method is MethodInfo { IsGenericMethod: true } mi ? mi.GetGenericArguments() : null;
            var position = 0;
            while (position < il.Length)
            {
                short value = il[position++];
                if (value == 0xFE) value = unchecked((short)(0xFE00 | il[position++]));
                if (!Table.TryGetValue(value, out var opCode))
                    throw new InvalidOperationException($"知らない命令 0x{value:X} を {type.FullName}.{method.Name} で読んだ（走査の誤り）");
                var operandSize = OperandSize(opCode.OperandType, il, position);
                if (opCode.OperandType is OperandType.InlineMethod or OperandType.InlineField or OperandType.InlineType or OperandType.InlineTok
                    && !ExcludedOpCodes.Contains(opCode.Value))
                {
                    var token = BitConverter.ToInt32(il, position);
                    MemberInfo? member = null;
                    try
                    {
                        member = method.Module.ResolveMember(token, typeArgs, methodArgs);
                    }
                    catch (Exception ex) when (ex is ArgumentException or BadImageFormatException or TypeLoadException or FileNotFoundException)
                    {
                        // 解決できない参照は数えない（試験の部品から見えない外の部品の型など）
                    }

                    AddMember(types, methods, member);
                }

                position += operandSize;
            }
        }

        return (types, methods);
    }

    /// <summary>外形と本体の両方。</summary>
    public static HashSet<Type> AllReferences(Type type)
    {
        var all = ShapeReferences(type);
        all.UnionWith(BodyReferences(type).Types);
        return all;
    }

    private static int OperandSize(OperandType operand, byte[] il, int position) => operand switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, position)),
        _ => 4,
    };

    private static void AddMember(HashSet<Type> types, HashSet<MethodBase> methods, MemberInfo? member)
    {
        switch (member)
        {
            case Type t:
                Add(types, t);
                break;
            case MethodBase m:
                methods.Add(m);
                if (m.DeclaringType is { } declaring) Add(types, declaring);
                if (m is MethodInfo info)
                {
                    Add(types, info.ReturnType);
                    if (info.IsGenericMethod)
                        foreach (var g in info.GetGenericArguments()) Add(types, g);
                }

                foreach (var p in m.GetParameters()) Add(types, p.ParameterType);
                break;
            case FieldInfo f:
                if (f.DeclaringType is { } fd) Add(types, fd);
                Add(types, f.FieldType);
                break;
        }
    }

    /// <summary>型を足し、総称型の引数・配列・参照・ポインタの要素の中まで辿る。</summary>
    private static void Add(HashSet<Type> found, Type? type)
    {
        if (type is null || type.IsGenericParameter) return;
        if (type.HasElementType)
        {
            Add(found, type.GetElementType());
            return;
        }

        if (!found.Add(type)) return;
        if (type.IsGenericType)
        {
            if (!type.IsGenericTypeDefinition) found.Add(type.GetGenericTypeDefinition());
            foreach (var g in type.GetGenericArguments()) Add(found, g);
        }
    }
}
