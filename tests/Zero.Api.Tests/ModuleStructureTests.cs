using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel.Data;

namespace Zero.Api.Tests;

/// <summary>
/// モジュールの構造の試験（docs/specs/m2-modules.md 3節・8節、tenant-isolation.md 7.2節の最後の項）。
/// アセンブリの参照の向き、DbContext が自分のスキーマだけを持つこと、医療機関で分ける表のエンティティに共通フィルタがあることを確かめる。
/// </summary>
[TestClass(DisableParallelization = true)] // 1つのアプリ・DBをクラスの試験で共有するので、ほかの試験と重ねない（TestParallelization.cs、#380）
public sealed class ModuleStructureTests(ZeroApiFactory factory) : IClassFixture<ZeroApiFactory>
{
    /// <summary>許す参照（m2-modules.md 3節）。モジュールを足したら、ここに向きを足す（足さないと試験が落ちる）。</summary>
    private static readonly Dictionary<string, string[]> AllowedReferences = new(StringComparer.Ordinal)
    {
        ["Zero.Kernel"] = [],
        ["Zero.Modules.Platform"] = [],
        ["Zero.Modules.Audit"] = ["Zero.Kernel"],
        // #1643（ADR-0072）。門の判定が Platform の環境の記録を読む。
        ["Zero.Modules.Tenancy"] = ["Zero.Kernel", "Zero.Modules.Audit", "Zero.Modules.Platform"],
        ["Zero.Modules.Access"] = ["Zero.Kernel", "Zero.Modules.Audit", "Zero.Modules.Tenancy"],
        // #1643（ADR-0072）。患者番号の門が Tenancy の判定を使う。
        ["Zero.Modules.Patients"] = ["Zero.Kernel", "Zero.Modules.Audit", "Zero.Modules.Tenancy", "Zero.Modules.Access"],
        // #244（docs/specs/visit-flow.md 4.1節、ADR-0023）。Tenancy は設計メモの表で許されているが、今は使わない。
        // #546（questionnaire-intake.md 3.3節、ADR-0054）。Reception は問診の画像を確かめる部品（Zero.ImageFiles）を使う。部品は何も参照しない（QI-14）。
        ["Zero.Modules.Reception"] = ["Zero.Kernel", "Zero.Modules.Audit", "Zero.Modules.Tenancy", "Zero.Modules.Access", "Zero.Modules.Patients", "Zero.ImageFiles"],
        ["Zero.ImageFiles"] = [],
        // #245（visit-flow.md 4.1節）。Records は Reception の公開の口（受付のロックと遷移）を使う。
        ["Zero.Modules.Records"] = ["Zero.Kernel", "Zero.Modules.Audit", "Zero.Modules.Tenancy", "Zero.Modules.Access", "Zero.Modules.Patients", "Zero.Modules.Reception"],
        // #246（visit-flow.md 4.1節）。BillingLink は Records の公開の口（確定した記録の事実）と Reception の公開の口（受付のロックと遷移）を使う。
        // #421（docs/specs/prescriptions.md 3.1節、ADR-0036）。Orders は Records が定める口（処方の下書きの有無）を実装し、Reception の受付のロックを使う。
        // #533（lab-results-import.md 3.2節、ADR-0045）。Orders は検査結果のファイルの読みの部品（Zero.LabResultFiles）を使う。部品は何も参照しない（LR-13）。
        ["Zero.Modules.Orders"] = ["Zero.Kernel", "Zero.Modules.Audit", "Zero.Modules.Tenancy", "Zero.Modules.Access", "Zero.Modules.Patients", "Zero.Modules.Reception", "Zero.Modules.Records", "Zero.LabResultFiles"],
        ["Zero.LabResultFiles"] = [],
        // #550（docs/specs/documents.md 4節、ADR-0063）。文書は出所の公開の読みの口（予診＝Records、検査結果・病名・処方＝Orders）を使う。本体の診療のモジュールの右端。
        ["Zero.Modules.Documents"] = ["Zero.Kernel", "Zero.Modules.Audit", "Zero.Modules.Tenancy", "Zero.Modules.Access", "Zero.Modules.Patients", "Zero.Modules.Reception", "Zero.Modules.Records", "Zero.Modules.Orders"],
        // BillingLink は BL-4 で Orders の公開の読みの口（確定した処方）を使う（prescriptions.md 13節の16。今は参照していない）。
        ["Zero.Modules.BillingLink"] = ["Zero.Kernel", "Zero.Modules.Audit", "Zero.Modules.Tenancy", "Zero.Modules.Access", "Zero.Modules.Patients", "Zero.Modules.Reception", "Zero.Modules.Records", "Zero.Modules.Orders"],
        // #273（docs/specs/care-followup.md 4.1節、ADR-0027）。診療支援層：業務の規則（Core）は Zero.* を参照しない。FHIR の変換（Fhir）は Core だけ。
        // 宿主は基盤（Kernel・Audit・Tenancy・Access）と Core・Fhir だけで、本体の診療のモジュール（Patients・Reception・Records・BillingLink）は参照しない。
        // #308（docs/specs/fhir-read-api.md 4.1節、ADR-0033）。Fhir と宿主は本体の読みの口の契約（Contracts.FhirRead）も参照する（連携元の種類 zero）。
        // Fhir は名前空間の定数のために Kernel を参照する（#307。正規URL ZeroFhirCanonical から作業のコード体系を組み立てる。fhir-interchange.md 4.1）。
        ["Zero.CareSupport.Core"] = [],
        ["Zero.CareSupport.Fhir"] = ["Zero.CareSupport.Core", "Zero.Kernel", "Zero.Contracts.FhirRead"],
        ["Zero.Modules.CareSupport"] = ["Zero.Kernel", "Zero.Modules.Audit", "Zero.Modules.Tenancy", "Zero.Modules.Access", "Zero.CareSupport.Core", "Zero.CareSupport.Fhir", "Zero.Contracts.FhirRead"],

        // #308（fhir-read-api.md 4.1節）。読みの口の契約は何も参照しない。FhirApi は業務のモジュールの公開の読みの口だけを使う。
        // #307（fhir-interchange.md 4.1節）で往復変換のために Records を足した。Tenancy は運用者の手順 --export-fhir が医療機関コードを引くのに使う。
        ["Zero.Contracts.FhirRead"] = [],
        ["Zero.Modules.FhirApi"] = ["Zero.Kernel", "Zero.Modules.Audit", "Zero.Modules.Tenancy", "Zero.Modules.Access", "Zero.Modules.Patients", "Zero.Modules.Reception", "Zero.Modules.Records", "Zero.Modules.Orders", "Zero.Contracts.FhirRead"],

        // 名前の決まりの外の部品も調べる（fhir-read-api.md 4.1節。v0.3 の #410 のセキュリティのレビュー）。模擬の相手は Kernel と BillingLink（csproj の注釈どおり）。
        // 組み立ての部品 Zero.Api は各モジュールと模擬の相手を参照する。読みの口の契約（Zero.Contracts.FhirRead）は含めない。
        ["Zero.ReceiptSystem.Mock"] = ["Zero.Kernel", "Zero.Modules.BillingLink"],
        // ORCA の部品（#430、billing-medical-data.md 5.1）。今は結果コードの分け方だけで、Kernel と BillingLink（部品の型）だけを参照する。
        ["Zero.ReceiptSystem.Orca"] = ["Zero.Kernel", "Zero.Modules.BillingLink"],
        // 架空患者データの生成器（#91、synthetic-patients.md 3.1節）。モジュールではない。Kernel・Audit・Patients（公開の登録の口）だけを参照し、
        // Access・Tenancy は参照しない（運用者向けの処理は Zero.Api の DevelopmentSeed が行う）。参照してよいのは Zero.Api だけ。
        ["Zero.SyntheticData"] = ["Zero.Kernel", "Zero.Modules.Audit", "Zero.Modules.Patients"],
        ["Zero.Api"] =
        [
            "Zero.Kernel", "Zero.Modules.Platform", "Zero.Modules.Audit", "Zero.Modules.Tenancy", "Zero.Modules.Access", "Zero.Modules.Patients", "Zero.Modules.Reception",
            "Zero.Modules.Records", "Zero.Modules.Orders", "Zero.Modules.Documents", "Zero.Modules.BillingLink", "Zero.Modules.CareSupport", "Zero.Modules.FhirApi", "Zero.ReceiptSystem.Mock",
            "Zero.SyntheticData",
        ],
    };

    /// <summary>表・スキーマ・DbContext を持たないモジュール（設計メモで決めたもの。fhir-read-api.md 4.1節）。</summary>
    private static readonly HashSet<string> ModulesWithoutTables = new(StringComparer.Ordinal) { "Zero.Modules.FhirApi" };

    /// <summary>医療機関で分けない表（TenantCatalogTests の対象外の一覧と同じ理由。共通フィルタを持たなくてよい）。</summary>
    private static readonly HashSet<string> NotTenantScopedTables = new(StringComparer.Ordinal) { "platform.instance", "tenancy.tenant", "tenancy.import_event" };

    /// <summary>
    /// 試験の出力にある Zero.* のアセンブリを、試験の部品（名前が .Tests で終わるもの）を除いてすべて。名前の決まりで絞らない
    /// （fhir-read-api.md 4.1節。名前の決まりの外の部品 Zero.Api・Zero.ReceiptSystem.Mock や、今後足す部品も調べる）。
    /// </summary>
    private static List<Assembly> ZeroAssemblies() =>
        Directory.EnumerateFiles(AppContext.BaseDirectory, "Zero.*.dll")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => name is not null && !name.EndsWith(".Tests", StringComparison.Ordinal))
            .Select(name => Assembly.Load(name!))
            .ToList();

    [Fact]
    [Trait("Req", "ADR-0016")]
    public void ADR0016_project_references_follow_the_module_dependency_direction()
    {
        var assemblies = ZeroAssemblies();
        Assert.Contains(assemblies, a => a.GetName().Name == "Zero.Kernel");
        Assert.Contains(assemblies, a => a.GetName().Name == "Zero.Modules.Tenancy");
        Assert.Contains(assemblies, a => a.GetName().Name == "Zero.Api"); // 集め方が壊れて名前の決まりの外を調べずに通るのを防ぐ
        Assert.Contains(assemblies, a => a.GetName().Name == "Zero.ReceiptSystem.Mock");

        var problems = new List<string>();
        foreach (var assembly in assemblies)
        {
            var name = assembly.GetName().Name!;
            if (!AllowedReferences.TryGetValue(name, out var allowed))
            {
                problems.Add($"{name}: 依存の向きの一覧にないモジュール（m2-modules.md 3節に足してから、この一覧に足す）");
                continue;
            }

            foreach (var reference in assembly.GetReferencedAssemblies().Select(r => r.Name!))
            {
                if ((reference == "Zero.Kernel" || reference.StartsWith("Zero.", StringComparison.Ordinal)) && !allowed.Contains(reference, StringComparer.Ordinal))
                {
                    problems.Add($"{name} → {reference} は許されていない参照");
                }
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_each_module_dbcontext_owns_only_its_schema_and_tenant_tables_have_the_tenant_filter()
    {
        using var client = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();

        var problems = new List<string>();
        var checkedContexts = 0;
        foreach (var assembly in ZeroAssemblies().Where(a => a.GetName().Name!.StartsWith("Zero.Modules.", StringComparison.Ordinal)))
        {
            var schema = assembly.GetTypes()
                .Where(t => t is { IsAbstract: true, IsSealed: true, IsPublic: true } && t.Name.EndsWith("Module", StringComparison.Ordinal))
                .Select(t => t.GetField("Schema", BindingFlags.Public | BindingFlags.Static)?.GetRawConstantValue() as string)
                .SingleOrDefault(s => s is not null);
            var contextTypes = assembly.GetTypes().Where(t => !t.IsAbstract && typeof(DbContext).IsAssignableFrom(t)).ToList();
            if (schema is null)
            {
                // 表・スキーマ・DbContext を持たないと設計で決めたモジュール（FhirApi。fhir-read-api.md 4.1節）だけは Schema を持たない。
                // DbContext を持つのに Schema がないモジュールは、これまでどおり落とす。
                if (contextTypes.Count > 0 || !ModulesWithoutTables.Contains(assembly.GetName().Name!))
                {
                    problems.Add($"{assembly.GetName().Name}: モジュールのクラスに Schema の定数がない");
                }

                continue;
            }

            foreach (var contextType in contextTypes)
            {
                if (scope.ServiceProvider.GetService(contextType) is not DbContext context)
                {
                    problems.Add($"{contextType.Name}: DI に登録されていない");
                    continue;
                }

                checkedContexts++;
                if (context.Model.GetDefaultSchema() != schema)
                {
                    problems.Add($"{contextType.Name}: 既定のスキーマが {context.Model.GetDefaultSchema()}（{schema} のはず）");
                }

                foreach (var entity in context.Model.GetEntityTypes())
                {
                    var table = $"{entity.GetSchema()}.{entity.GetTableName()}";
                    if (entity.GetSchema() != schema)
                    {
                        problems.Add($"{contextType.Name}: {entity.ClrType.Name} の表 {table} が自分のスキーマにない");
                    }

                    var hasFilter = entity.GetDeclaredQueryFilters().Count > 0;
                    if (!NotTenantScopedTables.Contains(table) && !(hasFilter && context is TenantScopedDbContext))
                    {
                        problems.Add($"{contextType.Name}: {table} は医療機関で分ける表なのに、共通フィルタを持つ TenantScopedDbContext にない");
                    }
                }
            }
        }

        Assert.True(checkedContexts >= 2, $"調べた DbContext が {checkedContexts} 個（Platform と Tenancy があるはず）");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }
}
