using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検査結果のファイルを読む部品 Zero.LabResultFiles の構造の試験（#533、設計メモ 3.2 と 10.1 の LR-13、ADR-0045 の決定2）。実装より先に qa が書いた。
/// 部品はどのプロジェクトも外の依存部品も参照せず、組み上がったアセンブリのメタデータの型の参照・メンバーの参照が「許すものの一覧」の中だけで、
/// ネイティブの呼び出し（P/Invoke）がなく、AllowUnsafeBlocks が真でないこと。受け取りの口が IFormFile などを使わず、取り込みで一時フォルダに取り込んだファイルの中身を持つファイルが残らないこと（#726 で、数ではなく中身の印で確かめる形にした）。
/// 設計メモが決めていなくて推測した点：部品のプロジェクトは src/Zero.LabResultFiles/Zero.LabResultFiles.csproj、組み上がったアセンブリは同じフォルダの bin/ obj/ 以下で一番新しい Zero.LabResultFiles.dll。
/// System.Runtime.CompilerServices の許す型の一覧は設計メモが「実装の PR で決める」としているので、最小の一覧を置いた（広げるときは PR 本文に理由とセキュリティのレビュー）。
/// </summary>
public sealed class Issue533LabResultStructureTests : Issue533LabResultTestBase
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !System.IO.File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("リポジトリの根が見つからない");
    }

    private static readonly string[] AllowedNamespaces =
    [
        "System.Text", "System.Text.Unicode", "System.Text.RegularExpressions", "System.Globalization", "System.Buffers",
        "System.Collections.Generic", "System.Collections.Immutable", "System.Linq",
    ];

    private static readonly string[] ForbiddenSystemTypes = ["Environment", "AppContext", "AppDomain", "GC", "Activator", "Console", "TimeProvider", "TimeZoneInfo"];

    private static readonly string[] AllowedCompilerServicesTypes =
    [
        "NullableAttribute", "NullableContextAttribute", "IsExternalInit", "RuntimeHelpers", "DefaultInterpolatedStringHandler", "CompilerGeneratedAttribute",
        "IsReadOnlyAttribute", "RequiredMemberAttribute", "CompilerFeatureRequiredAttribute", "ReferenceAssemblyAttribute", "RuntimeCompatibilityAttribute", "InterpolatedStringHandlerAttribute",
        "InterpolatedStringHandlerArgumentAttribute", "CallSite", "ITuple", "IteratorStateMachineAttribute", "AsyncStateMachineAttribute", "IsByRefLikeAttribute", "ScopedRefAttribute", "RefSafetyRulesAttribute",
        "CompilationRelaxationsAttribute", // コンパイラが必ず付ける（実行の振る舞いは変えない。外の資源に触れない）
    ];

    [Fact]
    [Trait("Req", "REQ-601-1")]
    public void LR13_the_file_reader_project_references_no_project_or_package_and_does_not_allow_unsafe_code()
    {
        var csproj = Path.Combine(RepoRoot(), "src", "Zero.LabResultFiles", "Zero.LabResultFiles.csproj");
        Assert.True(System.IO.File.Exists(csproj), "src/Zero.LabResultFiles/Zero.LabResultFiles.csproj がない");
        var text = System.IO.File.ReadAllText(csproj);
        Assert.DoesNotContain("ProjectReference", text, StringComparison.Ordinal);
        Assert.DoesNotContain("PackageReference", text, StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex(@"<AllowUnsafeBlocks>\s*true", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2)), text);
        // 部品のフォルダの中の追加のビルド設定（Directory.Build.props など）で参照を足していない
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src", "Zero.LabResultFiles"), "*.props", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))) // 組み上げの出力（NuGet が作る obj/*.nuget.g.props）は人が書いたものではない
            Assert.DoesNotContain("Reference", System.IO.File.ReadAllText(file), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-601-1")]
    public void LR13_the_built_assembly_references_only_allowed_types_and_members_has_no_native_calls_and_reads_no_clock()
    {
        var root = Path.Combine(RepoRoot(), "src", "Zero.LabResultFiles");
        var dll = Directory.Exists(root)
            ? Directory.EnumerateFiles(root, "Zero.LabResultFiles.dll", SearchOption.AllDirectories).OrderByDescending(System.IO.File.GetLastWriteTimeUtc).FirstOrDefault()
            : null;
        Assert.True(dll is not null, "組み上がった Zero.LabResultFiles.dll がない");
        using var stream = System.IO.File.OpenRead(dll);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();
        var problems = new List<string>();

        string NameOf(EntityHandle h) => h.Kind switch
        {
            HandleKind.TypeReference => TypeRefName(md, (TypeReferenceHandle)h),
            HandleKind.TypeDefinition => "(own)",
            HandleKind.TypeSpecification => "(spec)",
            _ => "(other)",
        };

        foreach (var handle in md.TypeReferences)
        {
            var name = TypeRefName(md, handle);
            var (ns, type) = Split(name);
            if (!IsAllowedType(ns, type)) problems.Add($"型 {name}");
        }

        foreach (var handle in md.MemberReferences)
        {
            var member = md.GetMemberReference(handle);
            var parent = NameOf(member.Parent);
            var memberName = md.GetString(member.Name);
            if (parent is "System.Diagnostics.DebuggableAttribute" && memberName is not ".ctor") problems.Add($"{parent}.{memberName}");
            if (parent is "System.Type" && memberName is not ("GetTypeFromHandle" or "op_Equality" or "op_Inequality")) problems.Add($"{parent}.{memberName}");
            if (parent is "System.DateTime" && memberName is "get_Now" or "get_UtcNow" or "get_Today") problems.Add($"{parent}.{memberName}");
            if (parent is "System.DateTimeOffset" && memberName is "get_Now" or "get_UtcNow") problems.Add($"{parent}.{memberName}");
            if (parent is "System.Runtime.CompilerServices.RuntimeHelpers" && memberName is not ("InitializeArray" or "get_OffsetToStringData" or "RunClassConstructor" or "IsReferenceOrContainsReferences"))
                problems.Add($"{parent}.{memberName}");
        }

        Assert.Empty(problems.Distinct());
        Assert.Equal(0, md.GetTableRowCount(TableIndex.ImplMap)); // P/Invoke（DllImport・LibraryImport）がない
        Assert.Equal(0, md.GetTableRowCount(TableIndex.ModuleRef));
        // 参照するアセンブリは標準のライブラリ（System.*）だけ
        foreach (var handle in md.AssemblyReferences)
        {
            var name = md.GetString(md.GetAssemblyReference(handle).Name);
            Assert.True(name.StartsWith("System.", StringComparison.Ordinal) || name is "System" or "netstandard" or "mscorlib", $"外のアセンブリを参照している：{name}");
            Assert.False(name is "System.Runtime.InteropServices" or "System.Diagnostics.Process" or "System.IO.FileSystem" or "System.Net.Http" or "System.Net.Sockets", $"許さないアセンブリ：{name}");
        }
    }

    private static string TypeRefName(MetadataReader md, TypeReferenceHandle h)
    {
        var t = md.GetTypeReference(h);
        var name = md.GetString(t.Name);
        if (t.ResolutionScope.Kind == HandleKind.TypeReference) return TypeRefName(md, (TypeReferenceHandle)t.ResolutionScope) + "+" + name; // 入れ子の型
        var ns = md.GetString(t.Namespace);
        return ns.Length == 0 ? name : ns + "." + name;
    }

    private static (string Namespace, string Type) Split(string full)
    {
        var plus = full.IndexOf('+', StringComparison.Ordinal);
        var outer = plus >= 0 ? full[..plus] : full;
        var dot = outer.LastIndexOf('.');
        return dot < 0 ? ("", outer) : (outer[..dot], outer[(dot + 1)..]);
    }

    private static bool IsAllowedType(string ns, string type)
    {
        if (AllowedNamespaces.Contains(ns, StringComparer.Ordinal)) return true; // 名前空間は完全一致だけ（前方一致で照らさない）
        if (ns == "System.Diagnostics") return type == "DebuggableAttribute"; // コンパイラが必ず付ける。名前で1つだけ許し、使える構築子も下で絞る
        if (ns == "System") return !ForbiddenSystemTypes.Contains(type, StringComparer.Ordinal);
        if (ns == "System.Runtime.CompilerServices") return AllowedCompilerServicesTypes.Contains(type, StringComparer.Ordinal);
        return false;
    }

    [Fact]
    [Trait("Req", "REQ-601-1")]
    public void LR13_the_allow_list_rule_itself_rejects_the_ways_that_a_deny_list_would_miss()
    {
        Assert.False(IsAllowedType("System.IO", "StreamReader"));
        Assert.False(IsAllowedType("System", "Environment"));
        Assert.False(IsAllowedType("System", "TimeProvider"));
        Assert.False(IsAllowedType("System.Text.Json", "JsonSerializer")); // System.Text を許しても下の名前空間は通らない
        Assert.False(IsAllowedType("System.Reflection", "Assembly"));
        Assert.False(IsAllowedType("System.Runtime.InteropServices", "NativeLibrary"));
        Assert.False(IsAllowedType("System.Runtime.CompilerServices", "UnsafeAccessorAttribute"));
        Assert.True(IsAllowedType("System.Text", "Encoding"));
        Assert.True(IsAllowedType("System", "DateOnly"));
    }

    [Fact]
    [Trait("Req", "REQ-601-1")]
    public void LR13_the_upload_entrance_does_not_use_IFormFile_ReadFormAsync_EnableBuffering_or_FromForm()
    {
        var src = Path.Combine(RepoRoot(), "src");
        var entrance = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => System.IO.File.ReadAllText(f).Contains("lab-result-imports", StringComparison.Ordinal))
            .ToArray();
        Assert.NotEmpty(entrance); // 取り込みの口がない
        foreach (var file in entrance)
        {
            var text = System.IO.File.ReadAllText(file);
            foreach (var forbidden in new[] { "IFormFile", "ReadFormAsync", "EnableBuffering", "[FromForm]", "Request.Form", "FormOptions" })
                Assert.DoesNotContain(forbidden, text, StringComparison.Ordinal);
        }

        Assert.Contains(entrance, f => System.IO.File.ReadAllText(f).Contains("MultipartReader", StringComparison.Ordinal));
        Assert.Contains(entrance, f => System.IO.File.ReadAllText(f).Contains("RequestSizeLimit", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "REQ-601-1")]
    public async Task LR13_importing_a_large_file_leaves_no_new_file_in_the_temp_folder()
    {
        // 一時フォルダのファイルの数は、並行に動くほかの試験（書き出しの試験など）も増やすので、数では確かめられない（CI で落ちた。#726）。
        // 取り込むファイルの各行に、この実行だけの印を入れ、取り込みの後に一時フォルダにある新しい（または書き換わった）ファイルに印が入っていないことを見る。
        // 印は UTF-8（受け取った本文の写し・文字のまま書いたもの）と UTF-16（.NET の文字列をそのまま書いたもの）の両方で探す。
        var c = await LrSetupAsync();
        var temp = Path.GetTempPath();
        var mark = $"LR13{Guid.NewGuid():N}";
        byte[][] patterns = [Encoding.UTF8.GetBytes(mark), Encoding.Unicode.GetBytes(mark)];
        // ほかの利用者の読めないフォルダ（/tmp の下など）で止まらないよう、読めないものは飛ばす
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var before = Directory.EnumerateFiles(temp, "*", options).ToHashSet(StringComparer.Ordinal);
        var startedAt = DateTime.UtcNow.AddSeconds(-2);

        // 64 KiB を超える本文（multipart の既定のバッファの閾値を超える）を、成功・拒否・上限超えの3通りで送る。上限超えの本文も同じ行の繰り返し（印を持つ）
        var rows = Enumerable.Range(0, 400).Select(i => R($"T{i:D4}", "", "", c.Today, item: "HBA1C", itemName: "HbA1c", name: new string('架', 60), refText: mark)).ToArray();
        var file = File(rows);
        Assert.True(file.Length > 65536);
        var tooLarge = new byte[1_048_576 + 100];
        for (var offset = 0; offset < tooLarge.Length; offset += file.Length)
            file.AsSpan(0, Math.Min(file.Length, tooLarge.Length - offset)).CopyTo(tooLarge.AsSpan(offset));
        Assert.Equal(System.Net.HttpStatusCode.Created, (await ImportAsync(c.S.Clerk, file)).Status);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await ImportAsync(c.S.Clerk, File(rows, trailer: 1))).Status);
        Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, (await ImportRawAsync(c.S.Clerk, tooLarge)).StatusCode);

        var leftovers = Directory.EnumerateFiles(temp, "*", options)
            .Where(path => !before.Contains(path) || LastWriteUtcOrMin(path) >= startedAt)
            .Where(path => ContainsAny(path, patterns))
            .ToArray();
        Assert.True(leftovers.Length == 0, $"取り込みで、取り込んだファイルの中身を持つファイルが一時フォルダに残った（暗号化なしの結果が残る）：{string.Join(", ", leftovers)}");
    }

    private static DateTime LastWriteUtcOrMin(string path)
    {
        try
        {
            return System.IO.File.GetLastWriteTimeUtc(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    /// <summary>
    /// ファイルにどれかの並びが含まれるか。印より短いもの（大きさ 0 と見えるソケット・名前付きパイプを含む。開くと止まりうる）は開かない。
    /// 数える間に消えたもの・読む権限のないもの（ほかの利用者のもの。この試験のプロセスが作ったものは読める）は飛ばす。
    /// ほかが占有して書いている途中のもの（開けずに IOException になる）は、少し待って開き直し、それでも開けなければ飛ばす（<see cref="OpenForScan"/>）。
    /// </summary>
    private static bool ContainsAny(string path, byte[][] patterns)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < patterns.Min(p => p.Length)) return false;
            // 大きなファイルでも記憶に載せきらないよう、区切って読む（区切りをまたぐ並びのため、前の区切りの末尾を重ねる）
            var overlap = patterns.Max(p => p.Length) - 1;
            var buffer = new byte[(1 << 20) + overlap];
            using var stream = OpenForScan(path);
            if (stream is null) return false;
            var kept = 0;
            int read;
            while ((read = stream.Read(buffer, kept, buffer.Length - kept)) > 0)
            {
                var filled = kept + read;
                if (patterns.Any(p => buffer.AsSpan(0, filled).IndexOf(p) >= 0)) return true;
                kept = Math.Min(overlap, filled);
                buffer.AsSpan(filled - kept, kept).CopyTo(buffer);
            }

            return false;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// 読むために開く。.NET は Linux でファイルを開くとき助言のロック（flock）をかけ、FileShare.None で開いた書き手は占有のロックを持つので、
    /// その間はこちらの共有のロックが取れず IOException（"being used by another process"）になる（#726 のレビュー）。
    /// 並行に動く書き出しの試験（PortableFiles.CreateOwnerOnlyFile・FhirExport.WriteOwnerOnlyAsync。どちらも FileShare.None）や、
    /// 同じ仮想マシンのほかのプロセスが書いている途中の一時ファイルがこれに当たる。書き終われば閉じるので、少し待って開き直す（合わせて最大およそ 5 秒）。
    /// それでも開けないものは飛ばして null を返す。飛ばすのは占有のロックを持ち続けるものだけで、.NET で占有のロックを取るのは FileShare.None で開いたときだけ。
    /// src で FileShare.None を使うのは上の書き出しの2か所（取り込みの経路にない）だけで、取り込みの後に閉じずに残ったファイルも、占有でなければ開いて確かめる。
    /// 消えたもの・フォルダが消えたもの（IOException の派生）と、権限がないもの（UnauthorizedAccessException）は、開き直さず呼び出し元の catch に任せる。
    /// </summary>
    private static FileStream? OpenForScan(string path)
    {
        const int attempts = 100;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            }
            catch (IOException e) when (e.GetType() == typeof(IOException))
            {
                if (attempt >= attempts) return null;
                Thread.Sleep(50);
            }
        }
    }
}
