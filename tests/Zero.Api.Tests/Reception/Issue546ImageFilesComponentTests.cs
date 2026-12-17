using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using static Zero.Api.Tests.Reception.Issue546ImageSamples;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 画像の部品 Zero.ImageFiles（#546、設計メモ docs/specs/questionnaire-intake.md 3.3・4.2、ADR-0054 の決定3）の試験：QI-14（構造）・QI-27（細工した入力への耐性）。
/// 実装前の受入テスト（qa が実装より先に書いた）。DB もアプリも使わない。
///
/// 部品はまだないので、型を参照せず、組み上がったアセンブリを読み込んで口を探す（試験のプロジェクトの参照を今は変えない）。
/// 設計メモが決めていなくて推測した点（実装で食い違えば、ここを合わせる）：
/// C1 アセンブリの名前は Zero.ImageFiles。口は名前が ImageFileInspector の型の公開の静的なメソッド Inspect(ReadOnlySpan&lt;byte&gt;, ImageLimits)。
/// C2 ImageLimits の値は、ImageLimits の型にある公開の静的な ImageLimits の項目（Default など）を使い、なければ引数のない構築子で作る。
/// C3 結果は名前が InspectedImage か ImageRejection の型（どちらも、共通の基底の型の派生でよい）。拒否の符号は Code の項目（文字か列挙）で、
///    綴りの '-' を除いて小文字で比べる（format-unsupported・FormatUnsupported のどちらでもよい）。InspectedImage は SanitizedBytes（byte[]・ReadOnlyMemory&lt;byte&gt; など）と Orientation を持つ。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue546ImageFilesComponentTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("リポジトリの根が見つからない");
    }

    // ---- QI-14：部品の構造 ----

    private static readonly string[] AllowedNamespaces =
    [
        "System.Text", "System.Text.Unicode", "System.Globalization", "System.Buffers", "System.Buffers.Binary",
        "System.Collections.Generic", "System.Collections.Immutable", "System.Linq",
    ];

    private static readonly string[] ForbiddenSystemTypes = ["Environment", "AppContext", "AppDomain", "GC", "Activator", "Console", "TimeProvider", "TimeZoneInfo"];

    private static readonly string[] AllowedCompilerServicesTypes =
    [
        "NullableAttribute", "NullableContextAttribute", "IsExternalInit", "RuntimeHelpers", "DefaultInterpolatedStringHandler", "CompilerGeneratedAttribute",
        "IsReadOnlyAttribute", "RequiredMemberAttribute", "CompilerFeatureRequiredAttribute", "ReferenceAssemblyAttribute", "RuntimeCompatibilityAttribute", "InterpolatedStringHandlerAttribute",
        "InterpolatedStringHandlerArgumentAttribute", "ITuple", "IteratorStateMachineAttribute", "IsByRefLikeAttribute", "ScopedRefAttribute", "RefSafetyRulesAttribute",
        "CompilationRelaxationsAttribute", "InlineArrayAttribute", "CollectionBuilderAttribute",
    ];

    private static bool IsAllowedType(string ns, string type)
    {
        if (AllowedNamespaces.Contains(ns, StringComparer.Ordinal)) return true; // 完全一致だけ
        if (ns == "System.Diagnostics") return type == "DebuggableAttribute";
        if (ns == "System") return !ForbiddenSystemTypes.Contains(type, StringComparer.Ordinal);
        if (ns == "System.Runtime.CompilerServices") return AllowedCompilerServicesTypes.Contains(type, StringComparer.Ordinal);
        return false;
    }

    [Fact]
    [Trait("Req", "NFR-036")]
    public void QI14_the_image_files_project_references_no_project_or_package_and_does_not_allow_unsafe_code()
    {
        var csproj = Path.Combine(RepoRoot(), "src", "Zero.ImageFiles", "Zero.ImageFiles.csproj");
        Assert.True(File.Exists(csproj), "src/Zero.ImageFiles/Zero.ImageFiles.csproj がない");
        var text = File.ReadAllText(csproj);
        Assert.DoesNotContain("ProjectReference", text, StringComparison.Ordinal);
        Assert.DoesNotContain("PackageReference", text, StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex(@"<AllowUnsafeBlocks>\s*true", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2)), text);
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(csproj)!, "*.props", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            Assert.DoesNotContain("Reference", File.ReadAllText(file), StringComparison.Ordinal);
        // SHA-256 は部品でなく本体が計算する（System.Security.Cryptography を部品に許さない）
        foreach (var source in Directory.EnumerateFiles(Path.GetDirectoryName(csproj)!, "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var code = File.ReadAllText(source);
            foreach (var forbidden in new[] { "System.IO.Compression", "System.Security.Cryptography", "DllImport", "LibraryImport", "unsafe " })
                Assert.DoesNotContain(forbidden, code, StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("Req", "NFR-036")]
    public void QI14_the_built_assembly_references_only_allowed_types_and_has_no_native_calls()
    {
        var dll = FindAssemblyPath();
        using var stream = File.OpenRead(dll);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();
        var problems = new List<string>();
        foreach (var handle in md.TypeReferences)
        {
            var name = TypeRefName(md, handle);
            var plus = name.IndexOf('+', StringComparison.Ordinal);
            var outer = plus >= 0 ? name[..plus] : name;
            var dot = outer.LastIndexOf('.');
            var (ns, type) = dot < 0 ? ("", outer) : (outer[..dot], outer[(dot + 1)..]);
            if (!IsAllowedType(ns, type)) problems.Add($"型 {name}");
        }

        foreach (var handle in md.MemberReferences)
        {
            var member = md.GetMemberReference(handle);
            if (member.Parent.Kind != HandleKind.TypeReference) continue;
            var parent = TypeRefName(md, (TypeReferenceHandle)member.Parent);
            var memberName = md.GetString(member.Name);
            if (parent is "System.Type" && memberName is not ("GetTypeFromHandle" or "op_Equality" or "op_Inequality")) problems.Add($"{parent}.{memberName}");
            if (parent is "System.DateTime" or "System.DateTimeOffset" && memberName is "get_Now" or "get_UtcNow" or "get_Today") problems.Add($"{parent}.{memberName}");
        }

        Assert.Empty(problems.Distinct());
        Assert.Equal(0, md.GetTableRowCount(TableIndex.ImplMap));
        Assert.Equal(0, md.GetTableRowCount(TableIndex.ModuleRef));
        foreach (var handle in md.AssemblyReferences)
        {
            var name = md.GetString(md.GetAssemblyReference(handle).Name);
            Assert.True(name.StartsWith("System.", StringComparison.Ordinal) || name is "System" or "netstandard" or "mscorlib", $"外のアセンブリを参照している：{name}");
            Assert.False(name is "System.Runtime.InteropServices" or "System.IO.Compression" or "System.Security.Cryptography" or "System.Net.Http", $"許さないアセンブリ：{name}");
        }
    }

    [Fact]
    [Trait("Req", "NFR-036")]
    public void QI14_the_allow_list_rule_rejects_a_reference_outside_it()
    {
        // 一覧の外の参照を1つ足すと落ちることを、規則そのものに当てて確かめる（壊して確かめる代わり。アセンブリを書き換えて確かめるのは実装の PR で一度）
        Assert.False(IsAllowedType("System.IO.Compression", "ZLibStream"));
        Assert.False(IsAllowedType("System.Security.Cryptography", "SHA256"));
        Assert.False(IsAllowedType("System.Runtime.InteropServices", "Marshal"));
        Assert.False(IsAllowedType("System.Buffers.Text", "Base64")); // System.Buffers を許しても下の名前空間は通らない
        Assert.False(IsAllowedType("System", "Environment"));
        Assert.True(IsAllowedType("System.Buffers.Binary", "BinaryPrimitives"));
        Assert.True(IsAllowedType("System", "ReadOnlySpan`1"));
    }

    private static string TypeRefName(MetadataReader md, TypeReferenceHandle h)
    {
        var t = md.GetTypeReference(h);
        var name = md.GetString(t.Name);
        if (t.ResolutionScope.Kind == HandleKind.TypeReference) return TypeRefName(md, (TypeReferenceHandle)t.ResolutionScope) + "+" + name;
        var ns = md.GetString(t.Namespace);
        return ns.Length == 0 ? name : ns + "." + name;
    }

    private static string FindAssemblyPath()
    {
        var beside = Path.Combine(AppContext.BaseDirectory, "Zero.ImageFiles.dll");
        if (File.Exists(beside)) return beside;
        var root = Path.Combine(RepoRoot(), "src", "Zero.ImageFiles");
        var built = Directory.Exists(root)
            ? Directory.EnumerateFiles(root, "Zero.ImageFiles.dll", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
            : null;
        Assert.True(built is not null, "組み上がった Zero.ImageFiles.dll がない");
        return built!;
    }

    // ---- QI-27：細工した入力への耐性 ----

    private delegate object InspectFn(byte[] file);

    private static readonly Lazy<InspectFn> Inspector = new(BuildInspector);

    /// <summary>Inspect(ReadOnlySpan&lt;byte&gt;, ImageLimits) を byte[] から呼ぶ口を、反射と IL で組む（ReadOnlySpan は反射の Invoke で渡せないため）。</summary>
    private static InspectFn BuildInspector()
    {
        var assembly = Assembly.LoadFrom(FindAssemblyPath());
        var type = assembly.GetTypes().Single(t => t.Name == "ImageFileInspector");
        var method = type.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "Inspect" && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(ReadOnlySpan<byte>));
        var limitsType = method.GetParameters()[1].ParameterType;
        var limits = limitsType.GetProperties(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(p => p.PropertyType == limitsType)?.GetValue(null)
                     ?? limitsType.GetFields(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(f => f.FieldType == limitsType)?.GetValue(null)
                     ?? Activator.CreateInstance(limitsType)!;
        var dm = new DynamicMethod("InspectProbe", typeof(object), [typeof(object), typeof(byte[])], typeof(Issue546ImageFilesComponentTests).Module, skipVisibility: true);
        var il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, typeof(ReadOnlySpan<byte>).GetMethod("op_Implicit", [typeof(byte[])])!);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(limitsType.IsValueType ? OpCodes.Unbox_Any : OpCodes.Castclass, limitsType);
        il.Emit(OpCodes.Call, method);
        if (method.ReturnType.IsValueType) il.Emit(OpCodes.Box, method.ReturnType);
        il.Emit(OpCodes.Ret);
        var call = (Func<object, byte[], object>)dm.CreateDelegate(typeof(Func<object, byte[], object>));
        return file => call(limits, file);
    }

    private sealed record Outcome(bool Accepted, string? Code, byte[]? Sanitized, int? Orientation, long AllocatedBytes, TimeSpan Elapsed);

    /// <summary>
    /// 1件を、別の糸で、決めた時間の中で調べる。InspectedImage・ImageRejection のほかの結果・例外は失敗にする。
    /// 確保した記憶は、その糸の確保の量（GC.GetAllocatedBytesForCurrentThread）の差で数える。
    /// </summary>
    private static Outcome Run(byte[] input, string label, TimeSpan limit)
    {
        var inspect = Inspector.Value;
        Outcome? outcome = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                var watch = Stopwatch.StartNew();
                var result = inspect(input);
                watch.Stop();
                var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                outcome = Classify(result, allocated, watch.Elapsed);
            }
            catch (Exception e)
            {
                failure = e is TargetInvocationException { InnerException: { } inner } ? inner : e;
            }
        }, maxStackSize: 1 << 20);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(limit), $"{label}：{limit.TotalSeconds} 秒の中で終わらない（位置の進まない繰り返しの疑い）");
        Assert.True(failure is null, $"{label}：結果でなく例外 {failure?.GetType().Name} が出た");
        return outcome!;
    }

    private static Outcome Classify(object result, long allocated, TimeSpan elapsed)
    {
        var (accepted, value) = Unwrap(result);
        if (accepted)
        {
            var bytesProp = value.GetType().GetProperty("SanitizedBytes")!;
            var raw = bytesProp.GetValue(value);
            var bytes = raw switch
            {
                byte[] b => b,
                ReadOnlyMemory<byte> m => m.ToArray(),
                Memory<byte> m => m.ToArray(),
                _ => throw new InvalidOperationException($"SanitizedBytes の型 {raw?.GetType().Name} を読めない"),
            };
            var orientation = Convert.ToInt32(value.GetType().GetProperty("Orientation")!.GetValue(value), System.Globalization.CultureInfo.InvariantCulture);
            return new Outcome(true, null, bytes, orientation, allocated, elapsed);
        }

        var code = value.GetType().GetProperty("Code")!.GetValue(value)!.ToString()!.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
        return new Outcome(false, code, null, null, allocated, elapsed);
    }

    private static (bool Accepted, object Value) Unwrap(object result)
    {
        static bool Is(Type t, string name)
        {
            for (var x = t; x is not null; x = x.BaseType) if (x.Name == name) return true;
            return false;
        }

        if (Is(result.GetType(), "InspectedImage")) return (true, result);
        if (Is(result.GetType(), "ImageRejection")) return (false, result);
        // 共通の入れ物（Image・Rejection の項目を持つ）にも合わせる
        foreach (var p in result.GetType().GetProperties())
        {
            var v = p.GetValue(result);
            if (v is null) continue;
            if (Is(v.GetType(), "InspectedImage")) return (true, v);
            if (Is(v.GetType(), "ImageRejection")) return (false, v);
        }

        throw new Xunit.Sdk.XunitException($"Inspect の結果 {result.GetType().Name} は InspectedImage でも ImageRejection でもない");
    }

    private static void AssertBounded(Outcome o, byte[] input, string label)
    {
        // 確保は入力の長さに比例する範囲まで（宣言の値で配列を作らない）。係数と定数は、出力の写し・区画の一覧・組み立てる APP0・APP1 を見込んだ緩い上限
        var bound = (8L * input.Length) + (256 * 1024);
        Assert.True(o.AllocatedBytes <= bound, $"{label}：確保した記憶 {o.AllocatedBytes} バイトが入力の長さ {input.Length} に比例する上限 {bound} を超えた");
    }

    private static byte[] ValidJpeg() => Jpeg(new() { ExifOrientation = 6, Comment = true, Icc = true });

    private static byte[] ValidPalettePng() => Png(colorType: 3, beforeIdat: [("tRNS", [0, 255]), TextChunk()]);

    private static byte[] ValidColorPng() => Png(colorType: 2, width: 16, height: 16, idatChunks: 3);

    [Fact]
    [Trait("Req", "NFR-036")]
    public void QI27_the_valid_samples_are_accepted_and_a_second_inspection_of_the_output_returns_the_same_bytes()
    {
        foreach (var (name, sample) in new[] { ("jpeg", ValidJpeg()), ("palette-png", ValidPalettePng()), ("color-png", ValidColorPng()) })
        {
            var first = Run(sample, name, TimeSpan.FromSeconds(5));
            Assert.True(first.Accepted, $"{name}：正しい見本が拒まれた（{first.Code}）");
            var second = Run(first.Sanitized!, name + "（2回目）", TimeSpan.FromSeconds(5));
            Assert.True(second.Accepted);
            Assert.Equal(first.Sanitized, second.Sanitized);
        }
    }

    /// <summary>
    /// 種 546（JPEG）・5461（パレットの PNG）・5462（カラーの PNG）で、ビットの反転・途中での切り詰め・長さの欄の書き換え（0、1、最大値、残りより1多い値）を当てた入力を
    /// 1つの見本あたり 1,000 件（計 3,000 件）流す。どの入力でも結果が返り、1件 1 秒の中で終わり、確保した記憶が入力の長さに比例する範囲に収まる。
    /// 落ちたときは種と入力の番号と変え方を出す（中身は出さない）。
    /// </summary>
    [Theory]
    [InlineData(546, "jpeg")]
    [InlineData(5461, "palette-png")]
    [InlineData(5462, "color-png")]
    [Trait("Req", "NFR-036")]
    public void QI27_seeded_mutations_of_valid_samples_always_return_a_result_in_time_and_in_bounded_memory(int seed, string sampleName)
    {
        var sample = sampleName switch { "jpeg" => ValidJpeg(), "palette-png" => ValidPalettePng(), _ => ValidColorPng() };
        var random = new Random(seed);
        for (var i = 0; i < 1000; i++)
        {
            var input = (byte[])sample.Clone();
            var how = random.Next(4);
            string label;
            switch (how)
            {
                case 0:
                    var flips = 1 + random.Next(8);
                    for (var f = 0; f < flips; f++) input[random.Next(input.Length)] ^= (byte)(1 << random.Next(8));
                    label = $"ビットの反転 {flips} 個";
                    break;
                case 1:
                    input = input.AsSpan(0, random.Next(input.Length)).ToArray();
                    label = $"切り詰め {input.Length} バイト";
                    break;
                default:
                    var at = LengthFieldOffsets(sample, sampleName.StartsWith("jpeg", StringComparison.Ordinal));
                    var pos = at[random.Next(at.Count)];
                    var remaining = input.Length - pos;
                    var values = sampleName == "jpeg" ? new[] { 0, 1, 0xFFFF, Math.Min(0xFFFF, remaining + 1) } : new[] { 0, 1, int.MaxValue, remaining + 1 };
                    var value = values[random.Next(values.Length)];
                    if (sampleName == "jpeg") BinaryPrimitives.WriteUInt16BigEndian(input.AsSpan(pos), (ushort)value);
                    else BinaryPrimitives.WriteUInt32BigEndian(input.AsSpan(pos), (uint)value);
                    label = $"長さの欄（位置 {pos}）を {value} に";
                    break;
            }

            var tag = $"種 {seed}・{sampleName}・入力 {i}・{label}";
            var o = Run(input, tag, TimeSpan.FromSeconds(1));
            AssertBounded(o, input, tag);
            if (!o.Accepted) Assert.True(o.Code is "unreadable" or "formatunsupported" or "dimensionstoolarge", $"{tag}：知らない拒否の符号 {o.Code}");
        }
    }

    /// <summary>見本の、区画・チャンクの長さの欄の位置（JPEG は区画のマーカーの後の2バイト、PNG はチャンクの先頭の4バイト）。</summary>
    private static List<int> LengthFieldOffsets(byte[] sample, bool jpeg)
    {
        var list = new List<int>();
        if (jpeg)
        {
            var i = 2;
            while (i + 4 <= sample.Length && sample[i] == 0xFF && sample[i + 1] != 0xD9)
            {
                list.Add(i + 2);
                if (sample[i + 1] == 0xDA) break;
                i += 2 + BinaryPrimitives.ReadUInt16BigEndian(sample.AsSpan(i + 2));
            }
        }
        else
        {
            var i = 8;
            while (i + 12 <= sample.Length)
            {
                list.Add(i);
                i += 12 + (int)BinaryPrimitives.ReadUInt32BigEndian(sample.AsSpan(i));
            }
        }

        return list;
    }

    public static TheoryData<string> Crafted => new()
    {
        "exif-next-ifd-points-to-itself", "exif-entry-count-65535", "app-segments-of-length-2-x-300000", "png-chunk-declared-2147483647",
        "sos-repeated-30000", "png-10001-chunks",
    };

    [Theory]
    [MemberData(nameof(Crafted))]
    [Trait("Req", "NFR-036")]
    public void QI27_named_crafted_inputs_end_with_422_or_a_sanitized_image_in_time_and_in_bounded_memory(string name)
    {
        byte[] input = name switch
        {
            "exif-next-ifd-points-to-itself" => Jpeg(new() { RawExifPayload = ExifPayload(6, nextIfdOffset: 8) }),
            "exif-entry-count-65535" => Jpeg(new() { RawExifPayload = ExifPayload(6, entryCountOverride: 65_535) }),
            "app-segments-of-length-2-x-300000" => Jpeg(new() { ExtraEmptyAppSegments = 300_000 }),
            "png-chunk-declared-2147483647" => DeclaredHugeChunk(),
            "sos-repeated-30000" => Jpeg(new() { Scans = 30_000 }),
            "png-10001-chunks" => Png(width: 64, height: 64, idatChunks: 10_001),
            _ => throw new InvalidOperationException(name),
        };
        var o = Run(input, name, TimeSpan.FromSeconds(2));
        AssertBounded(o, input, name);
        switch (name)
        {
            case "exif-next-ifd-points-to-itself":
            case "exif-entry-count-65535":
                // EXIF が規則に反するときは、拒まずに APP1 ごと落とし、向きを 1 にする（設計メモ 3.3）。辿らない形で 6 を読めた場合も害はないので、どちらかを許す
                if (o.Accepted)
                {
                    Assert.False(Contains(o.Sanitized!, ExifMark), $"{name}：EXIF の中身が残った");
                    if (name == "exif-entry-count-65535") Assert.Equal(1, o.Orientation);
                }
                else
                {
                    Assert.Equal("unreadable", o.Code);
                }

                break;
            default:
                Assert.False(o.Accepted, $"{name}：受け入れられた");
                Assert.Equal("unreadable", o.Code);
                break;
        }
    }

    private static byte[] DeclaredHugeChunk()
    {
        var png = Png();
        var b = new List<byte>(png.AsSpan(0, 33).ToArray()); // 印と IHDR
        b.AddRange(new byte[] { 0x7F, 0xFF, 0xFF, 0xFF });
        b.AddRange("IDAT"u8.ToArray());
        b.AddRange(new byte[64]);
        return [.. b];
    }
}
