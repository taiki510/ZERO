using Firely.Fhir.Packages;
using Firely.Fhir.Validation;
using Hl7.Fhir.Model;
using Hl7.Fhir.Specification.Source;
using Hl7.Fhir.Specification.Terminology;

namespace Zero.Experiments.E2;

/// <summary>
/// Firely の検証器で、手元の FHIR パッケージ（tgz）に対して検証する。実験 E1（#248）の FhirValidation と同じ作り。
/// パッケージはリポジトリの外に置き、E1 の fetch-packages.sh で取得する（SHA-256 を照合する）。
/// 値セットの展開の上限は、国内マスタのコードを素通りさせないために上げる（docs/research/jp-core-and-firely-sdk.md 4.5節）。
/// </summary>
internal sealed class FhirValidation
{
    public static readonly string[] PackageFiles =
    [
        "hl7.fhir.r4.core-4.0.1.tgz",
        "jp-core.r4-1.2.0-snap.tgz",
        "jpfhir-terminology.r4-2.2611.0.tgz",
    ];

    private readonly Validator _validator;

    public FhirValidation(string packageDirectory, IReadOnlyCollection<Resource> extraConformance)
    {
        var files = PackageFiles.Select(f => Path.Combine(packageDirectory, f)).ToArray();
        var packages = new FhirPackageSource(ModelInfo.ModelInspector, files);
        IAsyncResourceResolver source = packages;
        if (extraConformance.Count > 0)
        {
            var own = new InMemoryResourceResolver(extraConformance);
            source = new MultiResolver(packages, new SnapshotSource(new MultiResolver(own, packages)));
        }

        var resolver = new CachedResolver(source);
        var terminology = new LocalTerminologyService(resolver, new ValueSetExpanderSettings { MaxExpansionSize = 200_000 });
        _validator = new Validator(resolver, terminology);
    }

    public OperationOutcome Validate(Resource resource) => _validator.Validate(resource);
}
