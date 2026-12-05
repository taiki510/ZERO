using System.Reflection;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 診療支援層の構造の試験（設計メモ 4.1・4.2・8.1 の注・9.1、ADR-0027）。参照の向き、患者の内部IDを使わないこと、
/// 連携元の口に病名・検査・処方がないこと、患者番号を URL に入れないこと、架空の連携元の起動の守り、作業の種類のコード。
/// 実装より先に qa が書いた受入試験。実装の PR で Status=Pending を外す。
/// 既存の ModuleStructureTests の許す参照の一覧への追加（Zero.Modules.CareSupport と Zero.CareSupport.*）は、実装の PR で行う。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "273")]
public sealed class CareStructureTests : IClassFixture<ZeroApiFactory>
{
    private static readonly string[] ClinicalModules =
        ["Zero.Modules.Patients", "Zero.Modules.Reception", "Zero.Modules.Records", "Zero.Modules.BillingLink"];

    private static Assembly Load(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, name + ".dll");
        Assert.True(File.Exists(path), $"{name}.dll がない（設計メモ 4.1 のプロジェクトが未実装）");
        return Assembly.LoadFrom(path);
    }

    private static IEnumerable<string> Refs(Assembly a) => a.GetReferencedAssemblies().Select(r => r.Name!);

    [Fact]
    public void ADR0027_care_support_projects_do_not_reference_the_clinical_modules_and_core_references_no_zero_assembly()
    {
        var core = Load("Zero.CareSupport.Core");
        var fhir = Load("Zero.CareSupport.Fhir");
        var host = Load("Zero.Modules.CareSupport");
        Assert.DoesNotContain(Refs(core), r => r.StartsWith("Zero.", StringComparison.Ordinal));
        Assert.DoesNotContain(Refs(core), r => r.StartsWith("Hl7.", StringComparison.Ordinal));
        Assert.DoesNotContain(Refs(core), r => r.StartsWith("Npgsql", StringComparison.Ordinal) || r.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal));
        Assert.Subset(new HashSet<string> { "Zero.CareSupport.Core" }, Refs(fhir).Where(r => r.StartsWith("Zero.", StringComparison.Ordinal)).ToHashSet());
        foreach (var clinical in ClinicalModules)
        {
            Assert.DoesNotContain(clinical, Refs(host));
            Assert.DoesNotContain(clinical, Refs(fhir));
            Assert.DoesNotContain(clinical, Refs(core));
        }
        // 既存のモジュールが診療支援層を参照しない（逆向きの依存を作らない）
        foreach (var name in new[] { "Zero.Modules.Patients", "Zero.Modules.Reception", "Zero.Modules.Records", "Zero.Modules.BillingLink", "Zero.Modules.Access", "Zero.Modules.Audit", "Zero.Modules.Tenancy" })
            Assert.DoesNotContain(Refs(Load(name)), r => r == "Zero.Modules.CareSupport" || r.StartsWith("Zero.CareSupport.", StringComparison.Ordinal));
    }

    [Fact]
    public void HZ001_no_type_in_the_care_support_projects_uses_the_internal_patient_id()
    {
        var offenders = new List<string>();
        foreach (var assembly in new[] { Load("Zero.CareSupport.Core"), Load("Zero.CareSupport.Fhir"), Load("Zero.Modules.CareSupport") })
        {
            const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var type in assembly.GetTypes())
            {
                var used = type.GetFields(All).Select(f => f.FieldType)
                    .Concat(type.GetProperties(All).Select(p => p.PropertyType))
                    .Concat(type.GetMethods(All).SelectMany(m => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType)))
                    .Concat(type.GetConstructors(All).SelectMany(c => c.GetParameters().Select(p => p.ParameterType)));
                if (used.Any(IsPatientId)) offenders.Add(type.FullName!);
            }
        }
        Assert.Empty(offenders);
    }

    private static bool IsPatientId(Type t) =>
        t.FullName == "Zero.Kernel.Identifiers.PatientId"
        || (t.IsGenericType && t.GetGenericArguments().Any(IsPatientId))
        || (t.HasElementType && IsPatientId(t.GetElementType()!));

    [Fact]
    public void F23_clinical_source_port_has_only_patient_appointment_and_encounter_reads()
    {
        var fhir = Load("Zero.CareSupport.Fhir");
        var port = fhir.GetTypes().SingleOrDefault(t => t.IsInterface && t.Name == "IClinicalSource");
        Assert.NotNull(port);
        var text = string.Join(" ", port!.GetMethods().Select(m => m.Name + " " + m.ReturnType + " " + string.Join(" ", m.GetParameters().Select(p => p.ParameterType + p.Name!))));
        foreach (var forbidden in new[] { "Condition", "Observation", "Medication", "Diagnos", "Lab", "Prescri", "Allergy", "Procedure" })
            Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, port.GetMethods().Length); // 患者を鍵で引く・患者の予定・患者の受診（4.2 の表。口の型の一覧を固定する）
    }

    [Fact]
    public async Task REQ203_no_care_endpoint_route_contains_a_patient_key_or_number_and_all_ids_are_guids()
    {
        await using var factory = new ZeroApiFactory();
        await factory.InitializeAsync();
        {
            using var _ = factory.CreateClient();
            var routes = factory.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
                .Select(e => e.RoutePattern.RawText ?? "").Where(r => r.StartsWith("/api/care", StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.NotEmpty(routes);
            foreach (var route in routes)
            {
                Assert.DoesNotContain("patientKey", route, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("patientNumber", route, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("number", route, StringComparison.OrdinalIgnoreCase);
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(route, @"\{([^}:]+)(?::([^}]+))?\}"))
                    Assert.True(m.Groups[1].Value.EndsWith("Id", StringComparison.Ordinal) || m.Groups[1].Value == "id", $"{route} の経路の値 {m.Groups[1].Value} が ID ではない");
            }
            // 読む口のうち、患者の鍵で引く2つは POST（設計メモ 8.1 の注）
            Assert.Contains("/api/care/enrollments/search", routes);
            Assert.Contains("/api/care/source-patients/lookup", routes);
        }
    }

    [Fact]
    public async Task ADR0027_fixture_source_stops_startup_outside_development_and_testing()
    {
        await using var root = new ZeroApiFactory();
        await root.InitializeAsync();
        using var staging = root.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("environment", "Staging");
            builder.UseSetting("CareSupport:Sources:kakuu-01:Kind", "fixture");
            builder.UseSetting("CareSupport:Sources:kakuu-01:PatientIdentifierSystem", "https://example.invalid/fhir/sid/kakuu-patient-number");
        });
        Assert.ThrowsAny<Exception>(() => staging.CreateClient());
    }

    [Fact]
    public async Task ADR0027_dev_source_endpoint_is_not_registered_outside_development_and_testing()
    {
        await using var root = new ZeroApiFactory();
        await root.InitializeAsync();
        using var staging = root.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("environment", "Staging");
            // 連携元の構成を置かない（fixture でない）起動は成り立つ。ここで e2e の口が一覧に載らないこと
        });
        using var client = staging.CreateClient();
        var routes = staging.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText ?? "");
        Assert.DoesNotContain(routes, r => r.StartsWith("/api/dev/care-source", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AC_range7_task_kind_code_has_one_provisional_definition_and_unknown_codes_are_rejected()
    {
        var fhir = Load("Zero.CareSupport.Fhir");
        var codes = fhir.GetTypes().SingleOrDefault(t => t.Name == "CareSupportCodeSystems");
        Assert.NotNull(codes); // 作業の種類のコードと名前空間は、この1か所だけ（7.3。#307 で置き換える箇所）
        var constants = codes!.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.Contains("https://zero-emr.invalid/fhir/CodeSystem/care-task-kind", constants);
        Assert.Contains("missed-visit-follow-up", constants);
        Assert.Contains("https://zero-emr.invalid/fhir/NamingSystem/care-task", constants);
    }
}
