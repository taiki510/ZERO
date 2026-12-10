using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace Zero.Api.Tests.FhirApi.Interchange;

/// <summary>
/// #307（FHIR / JP Core の往復変換。リスクA）の受入試験：正規URLの1か所（T-U1・T-U2）と、往復変換の読みの口が診療支援層の側から届かないこと（T-U3・T-U4）。
/// 実装より先に、実装者とは別に qa が書いた（設計メモ docs/specs/fhir-interchange.md v0.3 の 3.1・3.2・4.1・4.2・4.4・9.1、ADR-0040）。実装の PR で Status=Pending を外す。
/// 往復変換の読みの口（IFhirInterchange*Reads）は、操作の権限と閲覧の記録を確かめずに医療機関の全患者の住所・電話・全部の版・印を読める口である。
/// 診療支援層（IFhirReadPort を使う側。AI に近い）から届くと vision の終了条件「AIから全患者情報…ができない」を崩すので、
/// (1) サーバーの容器に登録されていないこと（T-U4）と、(2) メソッドの本体まで見る走査で、届く道がないこと（T-U3 の (c)・(d)・(f)）を、二重に確かめる。
/// 走査が何も見ずに通るのを防ぐため、対照（(e) と、Zero.Api の本体の対照）は今の main のコードで通ることを確かめてある。
/// </summary>
[Trait("Issue", "307")]
[TestClass(DisableParallelization = true)] // サーバーの容器（ZeroApiFactory）をクラスで共有する（TestParallelization.cs、#380）
public sealed class Issue307StructureAcceptanceTests(ZeroApiFactory factory) : IClassFixture<ZeroApiFactory>
{
    private const string FhirApiNamespace = "Zero.Modules.FhirApi";

    /// <summary>試験の出力にある Zero.* のアセンブリを、試験の部品（.Tests で終わるもの）を除いてすべて。名前で絞らない（4.1）。</summary>
    private static List<Assembly> AllProductAssemblies() =>
        Directory.EnumerateFiles(AppContext.BaseDirectory, "Zero.*.dll")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => name is not null && !name.EndsWith(".Tests", StringComparison.Ordinal))
            .Select(name => Assembly.Load(name!))
            .ToList();

    private static IEnumerable<Type> TypesOf(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.OfType<Type>();
        }
    }

    private static Assembly FhirApi => Assembly.Load(InterchangeReflection.FhirApiAssembly);

    /// <summary>FhirApi の、製品の名前空間（Zero.Modules.FhirApi とその下）の型。コンパイラが足す型（&lt;PrivateImplementationDetails&gt;・埋め込みの属性・正規表現の生成物）は除く。</summary>
    private static List<Type> FhirApiProductTypes() =>
        TypesOf(FhirApi).Where(t => IlReferenceScanner.IsInNamespace(t, FhirApiNamespace)).ToList();

    private static bool IsInterchange(Type t) => IlReferenceScanner.IsInNamespace(t, InterchangeReflection.InterchangeNamespace);

    /// <summary>往復変換の読みの口2つと、その戻りの型（スナップショット。Patients・Records の型）を、プロパティの型まで辿って集める。</summary>
    private static HashSet<Type> InterchangeReadTypes()
    {
        var roots = new[] { InterchangeReflection.PatientReadsType, InterchangeReflection.RecordReadsType };
        var homes = new HashSet<Assembly> { roots[0].Assembly, roots[1].Assembly };
        var found = new HashSet<Type>();
        var queue = new Queue<Type>(roots);
        while (queue.Count > 0)
        {
            var type = queue.Dequeue();
            if (!found.Add(type)) continue;
            IEnumerable<Type> next = type.IsInterface
                ? type.GetMethods().SelectMany(m => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType))
                : type.GetProperties().Select(p => p.PropertyType);
            foreach (var t in next.SelectMany(Unwrap))
                if (homes.Contains(t.Assembly) && t.Name.Contains("Snapshot", StringComparison.Ordinal))
                    queue.Enqueue(t);
        }

        return found;
    }

    private static IEnumerable<Type> Unwrap(Type type)
    {
        if (type.HasElementType) return Unwrap(type.GetElementType()!);
        if (Nullable.GetUnderlyingType(type) is { } inner) return Unwrap(inner);
        return type.IsGenericType ? type.GetGenericArguments().SelectMany(Unwrap).Prepend(type) : [type];
    }

    private static string Names(IEnumerable<Type> types) => string.Join("、", types.Select(t => t.FullName).Order(StringComparer.Ordinal));

    // ---------- T-U1・T-U2：正規URLの1か所（範囲と形の3） ----------

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Zero.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("リポジトリの根（Zero.slnx）が見つからない");
    }

    [Fact]
    [Trait("Req", "T-U1")]
    public void AC3_T_U1_canonical_base_literal_appears_only_in_ZeroFhirCanonical_under_src()
    {
        var baseUrl = InterchangeReflection.Base;
        var host = new Uri(baseUrl).Host;
        var src = Path.Combine(RepositoryRoot(), "src");
        var files = Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => Path.GetExtension(f) is ".cs" or ".json" or ".xml" or ".csproj" or ".props" or ".resx" or ".txt" or ".sql")
            .ToList();
        Assert.True(files.Count > 50, "src の走査が何も読んでいない");

        var offending = files.Where(f => File.ReadAllText(f).Contains(host, StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(src, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["Zero.Kernel/Fhir/ZeroFhirCanonical.cs"], offending);
    }

    [Fact]
    [Trait("Req", "T-U1")]
    public void AC3_T_U1_existing_namespace_values_are_built_from_the_canonical_base_without_changing_their_paths()
    {
        // 値（パスの形）は変えない（3.3・4.2 の表）。期待値は ZeroFhirCanonical から組み立てる（4.2）。
        Assert.Equal(Zero.Kernel.Fhir.ZeroFhirNamespaces.PatientNumber, InterchangeReflection.Sid("patient-number"));
        Assert.Equal(Zero.Kernel.Fhir.ZeroFhirNamespaces.Appointment, InterchangeReflection.Sid("appointment"));
        Assert.Equal(Zero.Kernel.Fhir.ZeroFhirNamespaces.Encounter, InterchangeReflection.Sid("encounter"));
        Assert.Equal(Zero.Kernel.Fhir.ZeroFhirNamespaces.AppointmentKind, InterchangeReflection.CodeSystem("appointment-kind"));
        Assert.Equal(Zero.Kernel.Fhir.ZeroFhirNamespaces.Department, InterchangeReflection.CodeSystem("department"));
        Assert.Equal(Zero.CareSupport.Fhir.CareSupportCodeSystems.TaskKindSystem, InterchangeReflection.CodeSystem("care-task-kind"));
        Assert.Equal(Zero.CareSupport.Fhir.CareSupportCodeSystems.TaskIdentifierSystem, InterchangeReflection.NamingSystem("care-task"));
        Assert.Equal(InterchangeReflection.CodeSystem("demographics-change-kind"), InterchangeReflection.ChangeKindSystem);
        Assert.Equal(InterchangeReflection.StructureDefinition("identity-link-suspicion"), InterchangeReflection.SuspicionExtension);
        // 関数は Base の後ろに決まったパスを足すだけ
        Assert.Equal(InterchangeReflection.Base + "/sid/x", InterchangeReflection.Sid("x"));
        Assert.Equal(InterchangeReflection.Base + "/CodeSystem/x", InterchangeReflection.CodeSystem("x"));
        Assert.Equal(InterchangeReflection.Base + "/StructureDefinition/x", InterchangeReflection.StructureDefinition("x"));
        Assert.Equal(InterchangeReflection.Base + "/NamingSystem/x", InterchangeReflection.NamingSystem("x"));
    }

    /// <summary>
    /// #77（製品の名前とリポジトリの公開。区分3）で決まるまで、正規URLは .invalid の仮の値のまま公開しない（範囲と形の3）。
    /// Base を変えるときはこの試験を同時に直す（設計メモ 4.2：オーナーの判断 #77 を根拠に、期待値を新しい決定に合わせる変更）。
    /// </summary>
    [Fact]
    [Trait("Req", "T-U2")]
    public void AC3_T_U2_canonical_base_host_ends_with_invalid_until_issue_77()
    {
        var host = new Uri(InterchangeReflection.Base).Host;
        Assert.EndsWith(".invalid", host, StringComparison.Ordinal);
    }

    // ---------- T-U3：参照の向き（3.1・3.2・4.1） ----------

    [Fact]
    [Trait("Req", "T-U3")]
    public void AC_validation_T_U3_a_no_product_assembly_references_the_validator_or_package_loader()
    {
        var assemblies = AllProductAssemblies();
        Assert.Contains(assemblies, a => a.GetName().Name == "Zero.Api"); // 集め方が壊れて何も調べずに通るのを防ぐ
        var offending = assemblies
            .SelectMany(a => a.GetReferencedAssemblies().Select(r => (Assembly: a.GetName().Name!, Reference: r.Name!)))
            .Where(x => x.Reference.StartsWith("Firely.Fhir.Validation", StringComparison.Ordinal) || x.Reference == "Firely.Fhir.Packages")
            .Select(x => $"{x.Assembly} → {x.Reference}").ToArray();
        Assert.Empty(offending);
    }

    [Fact(Skip = Issue307Pending.SecondPullRequest)]
    [Trait("Status", "Pending")]
    [Trait("Req", "T-U3")]
    public void AC_isolation_T_U3_b_only_patients_records_and_fhirapi_reference_the_interchange_read_ports()
    {
        var readTypes = new HashSet<Type> { InterchangeReflection.PatientReadsType, InterchangeReflection.RecordReadsType };
        var users = AllProductAssemblies()
            .Where(a => TypesOf(a).Any(t => IlReferenceScanner.AllReferences(t).Overlaps(readTypes) || readTypes.Contains(t)))
            .Select(a => a.GetName().Name!).Order(StringComparer.Ordinal).ToArray();
        // 口を定める Patients・Records（実装する型）と、使う FhirApi だけ。Zero.Api（サーバーの組み立て）・診療支援層は参照しない。
        Assert.Empty(users.Except(["Zero.Modules.FhirApi", "Zero.Modules.Patients", "Zero.Modules.Records"], StringComparer.Ordinal));
        Assert.Contains("Zero.Modules.FhirApi", users);
    }

    [Fact(Skip = Issue307Pending.SecondPullRequest)]
    [Trait("Status", "Pending")]
    [Trait("Req", "T-U3")]
    public void AC_isolation_T_U3_c_only_interchange_namespace_types_reference_the_interchange_read_ports_in_shape_or_body()
    {
        var readTypes = InterchangeReadTypes();
        Assert.Contains(InterchangeReflection.PatientSnapshotType, readTypes);
        Assert.Contains(InterchangeReflection.RecordSnapshotType, readTypes);

        var types = FhirApiProductTypes();
        Assert.Contains(types, IsInterchange); // Interchange の型がある（無いと (c) は何も見ない）
        var offending = types.Where(t => !IsInterchange(t) && IlReferenceScanner.AllReferences(t).Overlaps(readTypes)).ToList();
        Assert.True(offending.Count == 0, $"Interchange の外の FhirApi の型が往復変換の読みの口を参照している：{Names(offending)}");
        // Interchange の中では実際に使っている（走査が本体を読めていることの、この試験の中の対照）
        Assert.Contains(types.Where(IsInterchange), t => IlReferenceScanner.BodyReferences(t).Types.Overlaps(readTypes));
    }

    [Fact]
    [Trait("Req", "T-U3")]
    public void AC_isolation_T_U3_d_read_port_side_and_interchange_side_of_fhirapi_do_not_reference_each_other()
    {
        var types = FhirApiProductTypes();
        var interchange = types.Where(IsInterchange).ToHashSet();
        var outside = types.Where(t => !IsInterchange(t)).ToHashSet();
        Assert.NotEmpty(interchange);
        // 読みの口の実装と FhirReadService が対象に入っている
        Assert.Contains(outside, t => t.Name == "ZeroCareSupportReadPort");
        Assert.Contains(outside, t => t.Name == "FhirReadService");

        var outsideToInside = outside.Where(t => IlReferenceScanner.AllReferences(t).Any(interchange.Contains)).ToList();
        Assert.True(outsideToInside.Count == 0, $"Interchange の外の型が往復変換の型を参照している：{Names(outsideToInside)}");

        var insideToOutside = interchange
            .Select(t => (Type: t, Refs: IlReferenceScanner.AllReferences(t).Where(r => outside.Contains(r) && !IlReferenceScanner.IsInNamespace(r, InterchangeReflection.InterchangeNamespace)).ToList()))
            .Where(x => x.Refs.Count > 0).ToList();
        Assert.True(insideToOutside.Count == 0,
            "往復変換の型が読みの口の側の FhirApi の型を参照している（共通に使ってよいのは Kernel の ZeroFhirCanonical・ZeroFhirNamespaces だけ）："
            + string.Join("；", insideToOutside.Select(x => $"{x.Type.FullName} → {Names(x.Refs)}")));
    }

    /// <summary>
    /// 対照 (e)：同じ走査で、FhirReadService（の非同期の状態機械）の本体に GetRequiredService&lt;IStandardApiPatientReads&gt;() が見つかる。
    /// 走査が本体を読めていない・総称メソッドの型引数を辿れていないと、(c)・(d) が何も見ずに通るため（E1 2.5 の「誤り0件は何も検査していないことがある」と同じ考え方）。
    /// 外形だけ（コンストラクタ・フィールド）では見つからないことも確かめ、本体の走査が要る理由を固定する。
    /// </summary>
    [Fact]
    [Trait("Req", "T-U3")]
    public void AC_isolation_T_U3_e_control_scanner_finds_GetRequiredService_of_standard_api_patient_reads_in_FhirReadService_body()
    {
        var service = TypesOf(FhirApi).Single(t => t.Name == "FhirReadService" && t.Namespace == FhirApiNamespace);
        var target = typeof(Zero.Modules.Patients.IStandardApiPatientReads);
        var withNested = AllNested(service).Prepend(service).ToList();

        var bodyCalls = withNested.SelectMany(t => IlReferenceScanner.BodyReferences(t).Methods).ToList();
        Assert.Contains(bodyCalls, m => m is MethodInfo { IsGenericMethod: true, Name: "GetRequiredService" } mi && mi.GetGenericArguments().Contains(target));
        Assert.Contains(withNested, t => IlReferenceScanner.BodyReferences(t).Types.Contains(target));
        // 外形には現れない（だから本体まで見る）
        Assert.DoesNotContain(target, IlReferenceScanner.ShapeReferences(service));
    }

    private static IEnumerable<Type> AllNested(Type type) =>
        type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic).SelectMany(n => AllNested(n).Prepend(n));

    /// <summary>(f) の対照：Zero.Api の OperatorCommands の本体に、今ある運用者の手順（TenantPortabilityCommands.ExportAsync）の呼び出しが見つかる。</summary>
    [Fact]
    [Trait("Req", "T-U3")]
    public void AC_isolation_T_U3_f_control_scanner_reads_zero_api_operator_command_bodies()
    {
        var api = Assembly.Load("Zero.Api");
        var operatorCommands = TypesOf(api).Single(t => t.Name == "OperatorCommands" && t.DeclaringType is null);
        var calls = AllNested(operatorCommands).Prepend(operatorCommands).SelectMany(t => IlReferenceScanner.BodyReferences(t).Methods).ToList();
        Assert.Contains(calls, m => m.Name == "ExportAsync" && m.DeclaringType?.Name == "TenantPortabilityCommands");
    }

    [Fact(Skip = Issue307Pending.SecondPullRequest)]
    [Trait("Status", "Pending")]
    [Trait("Req", "T-U3")]
    public void AC_isolation_T_U3_f_only_interchange_calls_AddFhirInterchange_and_only_interchange_and_OperatorCommands_reference_FhirExport()
    {
        var registerMethods = new[]
        {
            (InterchangeReflection.PatientReadsType.Assembly, "AddPatientsFhirInterchange"),
            (InterchangeReflection.RecordReadsType.Assembly, "AddRecordsFhirInterchange"),
        };
        foreach (var (assembly, name) in registerMethods)
        {
            Assert.Contains(TypesOf(assembly).SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static)),
                m => m.Name == name && m.GetParameters() is [{ ParameterType: var p }] && p == typeof(IServiceCollection)); // 4.4 の形
        }

        var fhirExport = InterchangeReflection.FindInterchange("FhirExport");
        var callersOfRegister = new List<string>();
        var referencesToExport = new List<string>();
        foreach (var type in AllProductAssemblies().SelectMany(TypesOf))
        {
            var (bodyTypes, methods) = IlReferenceScanner.BodyReferences(type);
            if (methods.Any(m => registerMethods.Any(r => m.Name == r.Item2 && m.DeclaringType?.Assembly == r.Item1)) && !IsInterchange(type))
                callersOfRegister.Add(type.FullName!);
            var refersExport = bodyTypes.Contains(fhirExport) || IlReferenceScanner.ShapeReferences(type).Contains(fhirExport);
            if (refersExport && type != fhirExport && !IsInterchange(type) && !IsOperatorCommands(type))
                referencesToExport.Add(type.FullName!);
        }

        Assert.True(callersOfRegister.Count == 0, $"Add*FhirInterchange を Interchange の外（サーバーの組み立てなど）で呼んでいる：{string.Join("、", callersOfRegister)}");
        Assert.True(referencesToExport.Count == 0, $"FhirExport を Interchange・OperatorCommands の外から参照している（HTTP の口から書き出しを起動させない）：{string.Join("、", referencesToExport)}");
        // OperatorCommands は実際に FhirExport を呼ぶ（--export-fhir の入口。6節の0）
        var operatorCommands = TypesOf(Assembly.Load("Zero.Api")).Single(t => t.Name == "OperatorCommands" && t.DeclaringType is null);
        Assert.Contains(AllNested(operatorCommands).Prepend(operatorCommands), t => IlReferenceScanner.BodyReferences(t).Types.Contains(fhirExport));
    }

    private static bool IsOperatorCommands(Type type)
    {
        while (type.DeclaringType is not null) type = type.DeclaringType;
        return type.Assembly.GetName().Name == "Zero.Api" && type.Name == "OperatorCommands";
    }

    // ---------- T-U4：サーバーの容器にこの口がない（3.1・4.1・4.4） ----------

    [Fact(Skip = Issue307Pending.SecondPullRequest)]
    [Trait("Status", "Pending")]
    [Trait("Req", "T-U4")]
    public void AC_isolation_T_U4_server_container_does_not_register_the_interchange_read_ports()
    {
        var isService = factory.Services.GetRequiredService<IServiceProviderIsService>();
        // 対照：同じ容器に、読みの口（#308・ADR-0034）が使う Patients の公開の読みの口は登録されている（容器を取り違えていない）
        Assert.True(isService.IsService(typeof(Zero.Modules.Patients.IStandardApiPatientReads)));

        foreach (var port in new[] { InterchangeReflection.PatientReadsType, InterchangeReflection.RecordReadsType })
        {
            Assert.False(isService.IsService(port), $"サーバーの容器に {port.Name} が登録されている");
            using var scope = factory.Services.CreateScope();
            Assert.Null(scope.ServiceProvider.GetService(port));
        }
    }
}
