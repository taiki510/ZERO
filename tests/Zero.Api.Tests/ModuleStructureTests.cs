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
        ["Zero.Modules.Tenancy"] = ["Zero.Kernel", "Zero.Modules.Audit"],
        ["Zero.Modules.Access"] = ["Zero.Kernel", "Zero.Modules.Audit", "Zero.Modules.Tenancy"],
        ["Zero.Modules.Patients"] = ["Zero.Kernel", "Zero.Modules.Audit", "Zero.Modules.Access"],
        // #244（docs/specs/visit-flow.md 4.1節、ADR-0023）。Tenancy は設計メモの表で許されているが、今は使わない。
        ["Zero.Modules.Reception"] = ["Zero.Kernel", "Zero.Modules.Audit", "Zero.Modules.Tenancy", "Zero.Modules.Access", "Zero.Modules.Patients"],
        // #245（visit-flow.md 4.1節）。Records は Reception の公開の口（受付のロックと遷移）を使う。
        ["Zero.Modules.Records"] = ["Zero.Kernel", "Zero.Modules.Audit", "Zero.Modules.Tenancy", "Zero.Modules.Access", "Zero.Modules.Patients", "Zero.Modules.Reception"],
        // #246（visit-flow.md 4.1節）。BillingLink は Records の公開の口（確定した記録の事実）と Reception の公開の口（受付のロックと遷移）を使う。
        ["Zero.Modules.BillingLink"] = ["Zero.Kernel", "Zero.Modules.Audit", "Zero.Modules.Tenancy", "Zero.Modules.Access", "Zero.Modules.Patients", "Zero.Modules.Reception", "Zero.Modules.Records"],
        // #273（docs/specs/care-followup.md 4.1節、ADR-0027）。診療支援層：業務の規則（Core）は Zero.* を参照しない。FHIR の変換（Fhir）は Core だけ。
        // 宿主は基盤（Kernel・Audit・Tenancy・Access）と Core・Fhir だけで、本体の診療のモジュール（Patients・Reception・Records・BillingLink）は参照しない。
        ["Zero.CareSupport.Core"] = [],
        ["Zero.CareSupport.Fhir"] = ["Zero.CareSupport.Core"],
        ["Zero.Modules.CareSupport"] = ["Zero.Kernel", "Zero.Modules.Audit", "Zero.Modules.Tenancy", "Zero.Modules.Access", "Zero.CareSupport.Core", "Zero.CareSupport.Fhir"],
    };

    /// <summary>医療機関で分けない表（TenantCatalogTests の対象外の一覧と同じ理由。共通フィルタを持たなくてよい）。</summary>
    private static readonly HashSet<string> NotTenantScopedTables = new(StringComparer.Ordinal) { "platform.instance", "tenancy.tenant" };

    private static List<Assembly> ZeroAssemblies() =>
        Directory.EnumerateFiles(AppContext.BaseDirectory, "Zero.*.dll")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => name is not null && (name == "Zero.Kernel" || name.StartsWith("Zero.Modules.", StringComparison.Ordinal) || name.StartsWith("Zero.CareSupport.", StringComparison.Ordinal)))
            .Select(name => Assembly.Load(name!))
            .ToList();

    [Fact]
    [Trait("Req", "ADR-0016")]
    public void ADR0016_project_references_follow_the_module_dependency_direction()
    {
        var assemblies = ZeroAssemblies();
        Assert.Contains(assemblies, a => a.GetName().Name == "Zero.Kernel");
        Assert.Contains(assemblies, a => a.GetName().Name == "Zero.Modules.Tenancy");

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
            if (schema is null)
            {
                problems.Add($"{assembly.GetName().Name}: モジュールのクラスに Schema の定数がない");
                continue;
            }

            foreach (var contextType in assembly.GetTypes().Where(t => !t.IsAbstract && typeof(DbContext).IsAssignableFrom(t)))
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
