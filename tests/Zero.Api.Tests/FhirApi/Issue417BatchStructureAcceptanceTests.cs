using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Reflection.Metadata;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 抽出の読みをまとめる batch の口（#417 順1、リスクA）の受入試験：構造（T-S3。AC7、#415）と、束の口にも医療機関・クライアントを渡す道がないこと（T-BA8）。
/// 実装より先に qa が書いた（設計メモ docs/specs/fhir-read-batch.md v0.2 の 4.1・4.2・5.1・13.1、ADR-0034）。
/// 型の名前空間は設計メモに書かれていないので、型は名前（と置き場所のアセンブリ）だけで探す。
/// ModuleStructureTests（既存）には足さず、新しい試験のクラスに置いた（既存の試験を変えない。実装の PR で ModuleStructureTests へ移してもよい）。
/// T-Z5（Issue308StructureAcceptanceTests。口のメソッドが ReadAsync の1つだけ）は ReadBatchAsync を足すと必ず落ちる。広げ方は PR 本文の「関門の変更の案」。
/// </summary>
[Trait("Issue", "417")]
public sealed class Issue417BatchStructureAcceptanceTests
{
    private static readonly string[] StandardApiTypes = ["IStandardApiPatientReads", "IStandardApiAppointmentReads", "IStandardApiEncounterReads", "IStandardApiLabReads", "IStandardApiNextVisitGuideReads"]; // 最後の2つは #562（missed-lab-follow-up.md 4.1）と #561（next-visit-follow-up.md 4.1）

    private static List<Assembly> AllProductAssemblies() =>
        Directory.EnumerateFiles(AppContext.BaseDirectory, "Zero.*.dll")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => name is not null && !name.EndsWith(".Tests", StringComparison.Ordinal))
            .Select(name => Assembly.Load(name!))
            .ToList();

    /// <summary>アセンブリのメタデータの型の参照（TypeReference）の名前。名前の決まりで絞らず、標準ライブラリ System.Reflection.Metadata で読む（4.2）。</summary>
    private static HashSet<string> ReferencedTypeNames(Assembly assembly)
    {
        using var stream = File.OpenRead(assembly.Location);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var handle in reader.TypeReferences) names.Add(reader.GetString(reader.GetTypeReference(handle).Name));
        return names;
    }

    private static string[] AssembliesReferencing(IEnumerable<Assembly> assemblies, params string[] typeNames) =>
        assemblies.Where(a => ReferencedTypeNames(a).Overlaps(typeNames)).Select(a => a.GetName().Name!).Order(StringComparer.Ordinal).ToArray();

    private static Type? FindType(string assemblyName, string typeName) =>
        Assembly.Load(assemblyName).GetTypes().SingleOrDefault(t => t.Name == typeName);

    [Fact]
    [Trait("Req", "T-S3")]
    public void AC7_T_S3_the_scan_of_type_references_finds_the_known_users_of_the_port_so_it_cannot_pass_by_checking_nothing()
    {
        // 今ある型（IFhirReadPort）で、型の参照の調べ方そのものを確かめる（T-S1 の答えと同じ3つ）。調べる部品は名前で絞らない。
        var assemblies = AllProductAssemblies();
        var names = assemblies.Select(a => a.GetName().Name!).ToHashSet(StringComparer.Ordinal);
        foreach (var required in new[] { "Zero.Api", "Zero.ReceiptSystem.Mock", "Zero.Modules.Records", "Zero.Modules.BillingLink", "Zero.Modules.FhirApi", "Zero.Modules.Patients", "Zero.Modules.Reception" })
            Assert.Contains(required, names);

        Assert.Equal(["Zero.CareSupport.Fhir", "Zero.Modules.CareSupport", "Zero.Modules.FhirApi"], AssembliesReferencing(assemblies, "IFhirReadPort"));
    }

    [Fact]
    [Trait("Req", "T-S3")]
    public void AC7_T_S3_only_fhirapi_references_the_standard_api_read_interfaces()
    {
        var assemblies = AllProductAssemblies();

        // 5つの型が定義されている（定義するのは Patients・Reception・Orders）。なければ「誰も参照しない」で通ってしまうので、先に確かめる
        Assert.NotNull(FindType("Zero.Modules.Patients", "IStandardApiPatientReads"));
        Assert.NotNull(FindType("Zero.Modules.Reception", "IStandardApiAppointmentReads"));
        Assert.NotNull(FindType("Zero.Modules.Reception", "IStandardApiEncounterReads"));
        Assert.NotNull(FindType("Zero.Modules.Orders", "IStandardApiLabReads"));
        Assert.NotNull(FindType("Zero.Modules.Orders", "IStandardApiNextVisitGuideReads"));

        // Records・BillingLink・Zero.Api・AI の部品は、どんな名前であってもこれらの型を使うと落ちる
        Assert.Equal(["Zero.Modules.FhirApi"], AssembliesReferencing(assemblies, StandardApiTypes));
        foreach (var type in StandardApiTypes)
            Assert.Equal(["Zero.Modules.FhirApi"], AssembliesReferencing(assemblies, type)); // 5つのそれぞれも FhirApi が使う
    }

    [Fact]
    [Trait("Req", "T-S3")]
    public void AC7_T_S3_the_standard_api_read_interfaces_have_the_methods_of_the_design()
    {
        var patients = FindType("Zero.Modules.Patients", "IStandardApiPatientReads")!;
        foreach (var name in new[] { "FindByNumberAsync", "FindIdentitiesByNumbersAsync", "GetIdentitiesAsync", "ExistingAsync" })
            Assert.Contains(patients.GetMethods(), m => m.Name == name);

        foreach (var typeName in new[] { "IStandardApiAppointmentReads", "IStandardApiEncounterReads" })
        {
            var type = FindType("Zero.Modules.Reception", typeName)!;
            Assert.Contains(type.GetMethods(), m => m.Name == "ListForPatientAsync");
            Assert.Contains(type.GetMethods(), m => m.Name == "ListForPatientsAsync");
        }
    }

    [Fact]
    [Trait("Req", "T-S3")]
    public void AC7_the_single_patient_lookups_that_moved_are_gone_from_the_old_public_directories_and_the_appointment_directory_is_gone()
    {
        var patientDirectory = FindType("Zero.Modules.Patients", "IPatientDirectory");
        if (patientDirectory is not null) Assert.DoesNotContain(patientDirectory.GetMethods(), m => m.Name == "FindByNumberAsync");
        var encounterDirectory = FindType("Zero.Modules.Reception", "IEncounterDirectory");
        if (encounterDirectory is not null) Assert.DoesNotContain(encounterDirectory.GetMethods(), m => m.Name == "ListForPatientAsync");
        Assert.Null(FindType("Zero.Modules.Reception", "IAppointmentDirectory"));
    }

    [Fact]
    [Trait("Req", "T-BA8")]
    public void AC8_T_BA8_port_has_exactly_read_and_read_batch_and_neither_takes_tenant_client_scope_or_staff()
    {
        var request = FhirReadReflection.RequestType;
        var port = FhirReadReflection.PortType;

        Assert.Equal(["ReadAsync", "ReadBatchAsync"], port.GetMethods().Select(m => m.Name).Order(StringComparer.Ordinal));
        var read = port.GetMethod("ReadAsync")!;
        Assert.Equal([request, typeof(CancellationToken)], read.GetParameters().Select(p => p.ParameterType));
        var batch = port.GetMethod("ReadBatchAsync")!;
        Assert.Equal([typeof(IReadOnlyList<>).MakeGenericType(request), typeof(CancellationToken)], batch.GetParameters().Select(p => p.ParameterType));
        Assert.Equal(typeof(Task<>).MakeGenericType(FhirReadReflection.ResponseType), batch.ReturnType);
        foreach (var method in new[] { read, batch })
        {
            foreach (var parameter in method.GetParameters())
            {
                foreach (var word in new[] { "tenant", "client", "scope", "staff", "user" })
                    Assert.DoesNotContain(word, parameter.Name!, StringComparison.OrdinalIgnoreCase);
            }
        }

        // 束の entry の型は、1件の読みの要求と同じ（医療機関・クライアント・職員の項目を足していない。T-Z5 と同じ確かめ）
        Assert.Equal(["Id", "Parameters", "ResourceType"], request.GetProperties().Select(p => p.Name).Where(n => n != "EqualityContract").Order(StringComparer.Ordinal));
        // 口は読むだけ（transaction のような書き込みを含む束の口を足さない）。契約のアセンブリの公開の口はこの1つ
        Assert.Single(port.Assembly.GetExportedTypes(), t => t.IsInterface);
    }
}
