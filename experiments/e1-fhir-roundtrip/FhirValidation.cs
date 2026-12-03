using Firely.Fhir.Packages;
using Firely.Fhir.Validation;
using Hl7.Fhir.Model;
using Hl7.Fhir.Specification.Source;
using Hl7.Fhir.Specification.Terminology;

namespace Zero.Experiments.E1;

/// <summary>
/// Firely の検証器で、手元の FHIR パッケージ（tgz）に対して検証する。パッケージはリポジトリの外に置く（fetch-packages.sh）。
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

    /// <summary>対照用：用語集を除いたもの（FHIR 本体と JP Core 1.2.0 だけ）。</summary>
    public static readonly string[] PackageFilesWithoutTerminology =
    [
        "hl7.fhir.r4.core-4.0.1.tgz",
        "jp-core.r4-1.2.0-snap.tgz",
    ];

    /// <summary>JP-CLINS（電子カルテ情報共有サービス）の Patient で試すときのパッケージ。JP Core 1.2.0 でなく 1.1.2-clins を使う。</summary>
    public static readonly string[] ClinsPackageFiles =
    [
        "hl7.fhir.r4.core-4.0.1.tgz",
        "jp-core.r4-1.1.2-clins-snap.tgz",
        "jpfhir-terminology.r4-2.2611.0.tgz",
        "jp-eCSCLINS.r4-1.13.0-snap.tgz",
    ];

    private readonly Validator _validator;

    public FhirValidation(string packageDirectory, IReadOnlyCollection<Resource> extraConformance)
        : this(packageDirectory, PackageFiles, extraConformance)
    {
    }

    public FhirValidation(string packageDirectory, IReadOnlyList<string> packageFiles, IReadOnlyCollection<Resource> extraConformance)
    {
        var files = packageFiles.Select(f => Path.Combine(packageDirectory, f)).ToArray();
        var packages = new FhirPackageSource(ModelInfo.ModelInspector, files);
        IAsyncResourceResolver source = packages;
        if (extraConformance.Count > 0)
        {
            // 独自の拡張の定義（差分だけ）は、スナップショットを作ってから使う。
            var own = new InMemoryResourceResolver(extraConformance);
            source = new MultiResolver(packages, new SnapshotSource(new MultiResolver(own, packages)));
        }

        var resolver = new CachedResolver(source);
        var terminology = new LocalTerminologyService(resolver, new ValueSetExpanderSettings { MaxExpansionSize = 200_000 });
        _validator = new Validator(resolver, terminology);
    }

    public OperationOutcome Validate(Resource resource) => _validator.Validate(resource);
}
