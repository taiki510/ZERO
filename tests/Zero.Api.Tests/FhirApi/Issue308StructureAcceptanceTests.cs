using System.Reflection;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 本体の標準 API の読みの基本形（#308、リスクA）の受入試験：構造（T-S1）と、要求の値で医療機関・クライアントを渡す道がないこと（T-Z5）。
/// 実装より先に qa が書いた（設計メモ docs/specs/fhir-read-api.md v0.3 の 4.1・4.2・12.1、ADR-0033）。実装の PR（#308）で Status=Pending を外した。
/// ModuleStructureTests（既存）は名前の決まりの内側だけを調べる。ここでは 4.1 のとおり、名前で絞らずに試験の出力の Zero.* をすべて調べる。
/// </summary>
[Trait("Issue", "308")]
public sealed class Issue308StructureAcceptanceTests
{
    private const string Contracts = "Zero.Contracts.FhirRead";

    /// <summary>口の型を参照してよい部品（4.1。ちょうどこの3つ）。</summary>
    private static readonly string[] PortUsers = ["Zero.CareSupport.Fhir", "Zero.Modules.CareSupport", "Zero.Modules.FhirApi"];

    /// <summary>試験の出力にある Zero.* のアセンブリを、試験の部品（.Tests で終わるもの）を除いてすべて。名前で絞らない（4.1）。</summary>
    private static List<Assembly> AllProductAssemblies() =>
        Directory.EnumerateFiles(AppContext.BaseDirectory, "Zero.*.dll")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => name is not null && !name.EndsWith(".Tests", StringComparison.Ordinal))
            .Select(name => Assembly.Load(name!))
            .ToList();

    private static string[] ZeroReferencesOf(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(r => r.Name!).Where(n => n.StartsWith("Zero.", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    [Trait("Req", "T-S1")]
    public void AC6_T_S1_the_set_of_assemblies_referencing_the_port_contract_is_exactly_fhirapi_caresupport_fhir_and_caresupport()
    {
        var assemblies = AllProductAssemblies();
        var names = assemblies.Select(a => a.GetName().Name!).ToHashSet(StringComparer.Ordinal);
        // 集め方が壊れて何も調べずに通るのを防ぐ
        foreach (var required in new[] { "Zero.Api", "Zero.ReceiptSystem.Mock", Contracts, "Zero.Modules.FhirApi", "Zero.CareSupport.Fhir", "Zero.Modules.CareSupport", "Zero.Kernel" })
            Assert.Contains(required, names);

        var referencing = assemblies.Where(a => ZeroReferencesOf(a).Contains(Contracts, StringComparer.Ordinal)).Select(a => a.GetName().Name!).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(PortUsers, referencing);
    }

    [Fact]
    [Trait("Req", "T-S1")]
    public void AC6_T_S1_contract_has_no_references_and_fhirapi_and_caresupport_follow_the_listed_directions()
    {
        var byName = AllProductAssemblies().ToDictionary(a => a.GetName().Name!, StringComparer.Ordinal);

        Assert.Empty(ZeroReferencesOf(byName[Contracts]));
        // #307：往復変換が Records の公開の読みの口を使う（fhir-interchange.md 4.1。ModuleStructureTests と同じ）。#562：検査の指示・結果の有無を Orders の読みの口で読む（missed-lab-follow-up.md 4節）
        string[] fhirApiAllowed = ["Zero.Contracts.FhirRead", "Zero.Kernel", "Zero.Modules.Access", "Zero.Modules.Audit", "Zero.Modules.Orders", "Zero.Modules.Patients", "Zero.Modules.Reception", "Zero.Modules.Records", "Zero.Modules.Tenancy"];
        Assert.Empty(ZeroReferencesOf(byName["Zero.Modules.FhirApi"]).Except(fhirApiAllowed, StringComparer.Ordinal));
        string[] careFhirAllowed = ["Zero.CareSupport.Core", "Zero.Contracts.FhirRead", "Zero.Kernel"];
        Assert.Empty(ZeroReferencesOf(byName["Zero.CareSupport.Fhir"]).Except(careFhirAllowed, StringComparer.Ordinal));
        // 診療支援層の宿主は FhirApi・Patients・Reception（と本体の診療のモジュール）を参照しない（ADR-0027）
        foreach (var forbidden in new[] { "Zero.Modules.FhirApi", "Zero.Modules.Patients", "Zero.Modules.Reception", "Zero.Modules.Records", "Zero.Modules.Orders", "Zero.Modules.BillingLink" })
        {
            Assert.DoesNotContain(forbidden, ZeroReferencesOf(byName["Zero.Modules.CareSupport"]));
            Assert.DoesNotContain(forbidden, ZeroReferencesOf(byName["Zero.CareSupport.Fhir"]));
        }

        Assert.DoesNotContain(Contracts, ZeroReferencesOf(byName["Zero.Api"]));
        Assert.Equal(["Zero.Kernel", "Zero.Modules.BillingLink"], ZeroReferencesOf(byName["Zero.ReceiptSystem.Mock"]));
        // Kernel に口を置かない（4.2）
        Assert.DoesNotContain(byName["Zero.Kernel"].GetTypes(), t => t.Name == "IFhirReadPort");
    }

    [Fact]
    [Trait("Req", "T-Z5")]
    public void AC6_T_Z5_request_and_port_have_no_tenant_or_client_parameter()
    {
        var request = FhirReadReflection.RequestType;
        var port = FhirReadReflection.PortType;

        var requestMembers = request.GetProperties().Select(p => p.Name)
            .Concat(request.GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.Name!)).ToArray();
        Assert.Equal(["Id", "Parameters", "ResourceType"], request.GetProperties().Select(p => p.Name).Where(n => n != "EqualityContract").Order(StringComparer.Ordinal));
        foreach (var member in requestMembers)
        {
            Assert.DoesNotContain("tenant", member, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("client", member, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("scope", member, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("staff", member, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("user", member, StringComparison.OrdinalIgnoreCase);
        }

        // #417（ADR-0034）で読みの束 ReadBatchAsync を足した。口のメソッドの集合は完全一致で確かめる（足すだけで数えない書き方にしない）。
        Assert.Equal(["ReadAsync", "ReadBatchAsync"], port.GetMethods().Select(m => m.Name).Order(StringComparer.Ordinal));
        var method = port.GetMethod("ReadAsync")!;
        Assert.Equal([request, typeof(CancellationToken)], method.GetParameters().Select(p => p.ParameterType));
        var batch = port.GetMethod("ReadBatchAsync")!;
        Assert.Equal([typeof(IReadOnlyList<>).MakeGenericType(request), typeof(CancellationToken)], batch.GetParameters().Select(p => p.ParameterType));
        Assert.Equal(typeof(Task<>).MakeGenericType(FhirReadReflection.ResponseType), batch.ReturnType);
        // 口のメソッドの引数の名前にも、医療機関・クライアント・職員を表す語を含まない（#417 で広げた確かめ）
        foreach (var parameter in port.GetMethods().SelectMany(m => m.GetParameters()))
        {
            Assert.DoesNotContain("tenant", parameter.Name!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("client", parameter.Name!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("scope", parameter.Name!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("staff", parameter.Name!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("user", parameter.Name!, StringComparison.OrdinalIgnoreCase);
        }

        // 口は読むだけ（書き込みの口を置かない）
        Assert.Single(port.Assembly.GetExportedTypes(), t => t.IsInterface);
    }
}
