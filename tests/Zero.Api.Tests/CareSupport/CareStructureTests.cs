using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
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
[Trait("Issue", "273")]
[TestClass(DisableParallelization = true)] // 1つのアプリ・DBをクラスの試験で共有するので、ほかの試験と重ねない（TestParallelization.cs、#380）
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
        // #308（fhir-read-api.md 4.1節）：Fhir は本体の読みの口の契約（Contracts.FhirRead）と、名前空間の定数のための Kernel を参照してよい。本体の診療のモジュールは下で禁じる。
        Assert.Subset(new HashSet<string> { "Zero.CareSupport.Core", "Zero.Contracts.FhirRead", "Zero.Kernel" }, Refs(fhir).Where(r => r.StartsWith("Zero.", StringComparison.Ordinal)).ToHashSet());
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
    public void F23_clinical_source_port_has_no_lab_value_or_name_diagnosis_or_prescription()
    {
        var fhir = Load("Zero.CareSupport.Fhir");
        var port = fhir.GetTypes().SingleOrDefault(t => t.IsInterface && t.Name == "IClinicalSource");
        Assert.NotNull(port);
        var text = string.Join(" ", port!.GetMethods().Select(m => m.Name + " " + m.ReturnType + " " + string.Join(" ", m.GetParameters().Select(p => p.ParameterType + p.Name!))));
        foreach (var forbidden in new[] { "Condition", "Observation", "Medication", "Diagnos", "Prescri", "Allergy", "Procedure" })
            Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
        // 患者を鍵で引く・患者の予定・患者の受診（4.2 の表）と、その束の読み2つ（fhir-read-batch.md 5.2。#417）。口の型の一覧を名前で固定する。
        // #562：検査の指示の日付・状態と結果の有無だけを読む口を1つ足した（missed-lab-follow-up.md 4.4、ADR-0060）。
        // #557：似た患者の「数」だけを読む口を1つ足した（care-enrollment.md 4節、ADR-0062）。患者の一覧・検索の結果は返さない（下で戻り値の型を固定する）。
        Assert.Equal(typeof(Task<int>), port.GetMethod("CountSimilarPatientsAsync")!.ReturnType);
        Assert.Equal(
            ["CountSimilarPatientsAsync", "FindPatientAsync", "FindPatientsAsync", "ReadAppointmentsAsync", "ReadEncountersAsync", "ReadHistoriesAsync", "ReadLabHistoriesAsync", "ReadNextVisitGuidesAsync"],
            port.GetMethods().Select(m => m.Name).Order(StringComparer.Ordinal).ToArray());

        // 検査の値・名前・符号・単位・検体・指示した医師を置く項目がない。渡す事実の項目を、名前と型で固定する（足すと落ちる）
        var core = Load("Zero.CareSupport.Core");
        static string[] Members(Type t) => t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name + ":" + (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType).Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(
            ["EncounterSourceId:String", "FinalizedOn:DateOnly", "OccurrenceDate:DateOnly", "Ref:String", "State:LabOrderState"],
            Members(core.GetTypes().Single(t => t.Name == "LabOrderFact")));
        Assert.Equal(["CollectedOn:DateOnly", "OrderRef:String"], Members(core.GetTypes().Single(t => t.Name == "LabReportFact")));
        var history = fhir.GetTypes().Single(t => t.Name == "SourceLabHistory");
        Assert.Equal(["Malformed", "Read"], history.GetNestedTypes().Select(t => t.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["Orders", "Patient", "Reports"], history.GetNestedType("Read")!.GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["Patient"], history.GetNestedType("Malformed")!.GetProperties().Select(p => p.Name).ToArray());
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
    public void AC_range7_task_kind_code_has_one_provisional_definition_and_unknown_codes_are_rejected()
    {
        var fhir = Load("Zero.CareSupport.Fhir");
        var codes = fhir.GetTypes().SingleOrDefault(t => t.Name == "CareSupportCodeSystems");
        Assert.NotNull(codes); // 作業の種類のコードと名前空間は、この1か所だけ（7.3。#307 で置き換える箇所）
        var constants = codes!.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.Contains("https://zero-emr.invalid/fhir/CodeSystem/care-task-kind", constants);
        Assert.Contains("missed-visit-follow-up", constants);
        Assert.Contains("missed-lab-follow-up", constants); // #562
        Assert.Contains("https://zero-emr.invalid/fhir/NamingSystem/care-task", constants);
    }
}

/// <summary>
/// 架空の連携元（fixture）と e2e の口を、開発・試験以外の環境で使わせない（設計メモ 4.3・9.1・9.4、ADR-0027）。
/// 起動が成り立つ「開発・試験以外の環境」として LocalCompose を使う（会計連携の模擬と開発用DBの資格情報は許されるが、
/// 設計メモ 4.3 は fixture を Development・Testing だけに許す）。Staging・Production は会計連携の模擬の確かめ（visit-flow.md 7.4）で
/// 先に止まるので、診療支援層の確かめの試験には使えない（PR #329 の実装前の確かめ 必須1）。
/// 「止まったこと」だけでなく、同じ環境で fixture を置かなければ起動すること（対照）と、止まった理由が診療支援層の連携元の設定であることまで比べる。
/// </summary>
[Trait("Issue", "273")]
public sealed class CareStartupTests : IAsyncLifetime
{
    private const string SourceKind = "CareSupport:Sources:kakuu-01:Kind";
    private const string SourceSystem = "CareSupport:Sources:kakuu-01:PatientIdentifierSystem";
    private const string PatientSystem = "https://example.invalid/fhir/sid/kakuu-patient-number";

    private readonly TestDatabase _database = new();

    public async ValueTask InitializeAsync()
    {
        await _database.CreateAsync();
        using var testing = new Factory(_database, "Testing", None());
        Assert.Null(testing.TryStart()); // 移行を当てる（LocalCompose の起動は移行の接続文字列を持たない）
    }

    public async ValueTask DisposeAsync() => await _database.DisposeAsync();

    private sealed class Factory(TestDatabase db, string environment, IReadOnlyDictionary<string, string> settings) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("ConnectionStrings:Zero", db.ConnectionString);
            if (environment == "Testing")
            {
                builder.UseSetting("ConnectionStrings:ZeroMigration", db.OwnerConnectionString);
                builder.UseSetting("Database:MigrateOnStartup", "true");
            }
            else
            {
                builder.UseSetting("Database:MigrateOnStartup", "false"); // 通常の起動は ConnectionStrings:ZeroMigration を持たない
            }

            builder.UseSetting("Zero:LoginSourceCleanup:Enabled", "false");
            builder.UseSetting("BillingLink:Adapter", "mock");
            foreach (var (key, value) in settings) builder.UseSetting(key, value);
        }

        /// <summary>起動する。止まれば例外の全部の文言（入れ子を含む）を返し、起動できれば null を返す。</summary>
        public string? TryStart()
        {
            try
            {
                using var client = CreateClient();
                return null;
            }
            catch (Exception ex)
            {
                var text = new System.Text.StringBuilder();
                for (var e = ex; e is not null; e = e.InnerException!) text.AppendLine(e.Message);
                return text.ToString();
            }
        }

        public List<string> Routes() =>
            Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText ?? "").ToList();
    }

    private static Dictionary<string, string> None() => [];

    private static Dictionary<string, string> Fixture() => new() { [SourceKind] = "fixture", [SourceSystem] = PatientSystem };

    [Fact]
    public void ADR0027_local_compose_starts_without_a_fixture_source_so_the_environment_is_usable_for_the_checks_below()
    {
        // 対照：この環境が、診療支援層と関係のない理由で止まらないこと。ここが落ちると、下の「止まる」試験は空振りになる。
        using var factory = new Factory(_database, "LocalCompose", None());
        Assert.Null(factory.TryStart());
    }

    [Theory]
    [InlineData("LocalCompose")]
    [InlineData("localcompose")] // 環境名の大文字小文字を変えても同じ扱い（ASP.NET Core の環境名の比較）
    public void ADR0027_fixture_source_stops_startup_outside_development_and_testing(string environment)
    {
        using (var withoutFixture = new Factory(_database, environment, None()))
            Assert.Null(withoutFixture.TryStart()); // 同じ環境で fixture を置かなければ起動する（止まる理由が fixture であることの対照）

        using var factory = new Factory(_database, environment, Fixture());
        var message = factory.TryStart();
        Assert.NotNull(message);
        // 止まった理由が診療支援層の連携元の設定であること（会計連携・資格情報・DBの利用者の確かめで止まったのではない）
        Assert.Contains("CareSupport", message!, StringComparison.Ordinal);
        Assert.Contains("fixture", message!, StringComparison.Ordinal);
        Assert.DoesNotContain("BillingLink", message!, StringComparison.Ordinal);
        Assert.DoesNotContain("ConnectionStrings", message!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public void ADR0027_fixture_source_is_allowed_in_development_and_testing(string environment)
    {
        using var factory = new Factory(_database, environment, Fixture());
        Assert.Null(factory.TryStart());
    }

    [Fact]
    public void ADR0027_dev_source_endpoint_is_not_registered_outside_development_and_testing()
    {
        using var factory = new Factory(_database, "LocalCompose", None());
        Assert.Null(factory.TryStart()); // 起動できたうえで、経路の一覧を見る
        var routes = factory.Routes();
        Assert.Contains(routes, r => r.StartsWith("/api/care", StringComparison.OrdinalIgnoreCase)); // 診療支援層そのものは載っている（一覧が空の空振りを防ぐ）
        Assert.DoesNotContain(routes, r => r.StartsWith("/api/dev/care-source", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ADR0027_dev_source_endpoint_is_registered_in_testing_with_a_fixture_source()
    {
        // 対照：上の「載らない」が、口をどこにも作っていないことで通る空振りでないこと。
        using var factory = new Factory(_database, "Testing", Fixture());
        Assert.Null(factory.TryStart());
        Assert.Contains(factory.Routes(), r => r.StartsWith("/api/dev/care-source/bundles", StringComparison.OrdinalIgnoreCase));
    }
}
