using System.Reflection;
using System.Runtime.CompilerServices;
using Zero.Api.Tests.FhirApi.Interchange;
using Zero.Modules.Patients;

namespace Zero.Api.Tests.SyntheticData;

/// <summary>
/// 登録の公開の口と生成器の構造の試験（docs/specs/synthetic-patients.md 7.3節 T11・T13、#91 の受入条件4・5）。
/// アセンブリの参照の向き（T12）は <see cref="ModuleStructureTests"/> の一覧に足した。
/// </summary>
public sealed class SyntheticDataStructureTests
{
    private static readonly string[] MayReferenceRegistrar = ["Zero.Modules.Patients", "Zero.SyntheticData"];

    private static List<Assembly> ProductAssemblies() =>
        [.. Directory.EnumerateFiles(AppContext.BaseDirectory, "Zero.*.dll")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => name is not null && !name.EndsWith(".Tests", StringComparison.Ordinal))
            .Select(name => Assembly.Load(name!))];

    private static Type[] TypesOf(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            throw new InvalidOperationException($"{assembly.GetName().Name} の型を読めません（走査の誤り）：{string.Join("; ", ex.LoaderExceptions.Select(e => e?.Message))}");
        }
    }

    private static bool References(Type type, Type target)
    {
        var (types, methods) = IlReferenceScanner.BodyReferences(type);
        return types.Contains(target)
            || IlReferenceScanner.ShapeReferences(type).Contains(target)
            || methods.Any(m => m.DeclaringType == target);
    }

    [Fact]
    [Trait("Req", "#91-AC4")]
    public void Issue91_AC4_T11_only_patients_and_the_generator_reference_the_registration_port()
    {
        var port = typeof(IPatientRegistrar);
        var offenders = new List<string>();
        var referencing = new List<string>();
        foreach (var assembly in ProductAssemblies())
        {
            var name = assembly.GetName().Name!;
            foreach (var type in TypesOf(assembly).Where(t => t != port))
            {
                if (!References(type, port))
                {
                    continue;
                }

                referencing.Add(name);
                if (!MayReferenceRegistrar.Contains(name, StringComparer.Ordinal))
                {
                    offenders.Add($"{name}: {type.FullName}");
                }
            }
        }

        Assert.True(offenders.Count == 0, "IPatientRegistrar を参照してはいけない製品のアセンブリ：" + string.Join(", ", offenders));

        // 走査が空振りしていないこと：Patients（実装とエンドポイント）と生成器は、実際に参照している。
        Assert.Contains("Zero.Modules.Patients", referencing);
        Assert.Contains("Zero.SyntheticData", referencing);
    }

    [Fact]
    [Trait("Req", "#91-AC4")]
    public void Issue91_AC4_SD2_only_patients_and_the_generator_reference_the_insurance_and_allergy_write_ports()
    {
        foreach (var port in new[] { typeof(IPatientInsuranceRecorder), typeof(IPatientAllergyRecorder) })
        {
            var offenders = new List<string>();
            var referencing = new List<string>();
            foreach (var assembly in ProductAssemblies())
            {
                var name = assembly.GetName().Name!;
                foreach (var type in TypesOf(assembly).Where(t => t != port))
                {
                    if (!References(type, port))
                    {
                        continue;
                    }

                    referencing.Add(name);
                    if (!MayReferenceRegistrar.Contains(name, StringComparer.Ordinal))
                    {
                        offenders.Add($"{name}: {type.FullName}");
                    }
                }
            }

            Assert.True(offenders.Count == 0, $"{port.Name} を参照してはいけない製品のアセンブリ：" + string.Join(", ", offenders));
            Assert.Contains("Zero.Modules.Patients", referencing); // 走査が空振りしていない（実装が自分の口を参照している）
            Assert.Contains("Zero.SyntheticData", referencing);
        }
    }

    [Fact]
    [Trait("Req", "#91-AC4")]
    public void Issue91_AC4_SD2_the_allergy_port_has_no_read_method_and_returns_no_content()
    {
        // patient-background.md 12節：職種を照らさずにアレルギーを返す公開メソッドを作らない。口は書き込みの1つだけで、結果は原因・症状を持たない。
        var methods = typeof(IPatientAllergyRecorder).GetMethods();
        Assert.Equal(["CreateAsync"], methods.Select(m => m.Name).ToArray());
        var members = typeof(PatientAllergyCreateResult).GetProperties().Select(p => p.Name).ToList();
        Assert.DoesNotContain("Cause", members);
        Assert.DoesNotContain("Symptom", members);
        Assert.Equal(["RecordAsync"], typeof(IPatientInsuranceRecorder).GetMethods().Select(m => m.Name).ToArray());
        var insuranceMembers = typeof(PatientInsuranceRecordResult).GetProperties().Select(p => p.Name).ToList();
        Assert.DoesNotContain("InsurerNumber", insuranceMembers);
        Assert.DoesNotContain("InsuredNumber", insuranceMembers);
    }

    [Fact]
    [Trait("Req", "#91-AC4")]
    public void Issue91_AC4_T11_a_scan_of_the_whole_product_finds_a_planted_reference_in_the_test_assembly()
    {
        // 走査の確かめ（壊して確かめる代わり）：この試験の部品がポートを参照していれば、走査は見つける。
        Assert.True(References(typeof(PlantedReference), typeof(IPatientRegistrar)));
    }

    [Fact]
    [Trait("Req", "#91-AC4")]
    public void Issue91_AC4_T13_the_generator_has_no_database_library_reference_no_public_types_and_shows_internals_only_to_the_api_and_tests()
    {
        var generator = ProductAssemblies().Single(a => a.GetName().Name == "Zero.SyntheticData");
        var references = generator.GetReferencedAssemblies().Select(r => r.Name!).ToList();
        Assert.DoesNotContain(references, r => r.StartsWith("Npgsql", StringComparison.Ordinal) || r.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal));
        Assert.DoesNotContain("Zero.Modules.Access", references);
        Assert.DoesNotContain("Zero.Modules.Tenancy", references);
        Assert.Empty(generator.GetExportedTypes());

        var visibleTo = generator.GetCustomAttributes<InternalsVisibleToAttribute>().Select(a => a.AssemblyName).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["Zero.Api", "Zero.Api.Tests"], visibleTo);
    }

    private sealed class PlantedReference(IPatientRegistrar registrar)
    {
        public IPatientRegistrar Registrar => registrar;
    }
}
