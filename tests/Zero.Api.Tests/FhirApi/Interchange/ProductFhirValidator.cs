using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Firely.Fhir.Packages;
using Firely.Fhir.Validation;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using Hl7.Fhir.Specification.Source;
using Hl7.Fhir.Specification.Terminology;
using Zero.Modules.FhirApi.Interchange;

namespace Zero.Api.Tests.FhirApi.Interchange;

/// <summary>
/// 製品の検証器（#307、docs/specs/fhir-interchange.md 7.2、ADR-0040）。試験の部品の1か所だけに置く（検証器とパッケージの読み込みは試験だけの依存。3.2）。
/// FHIR 本体 4.0.1・JP Core 1.2.0・JP の用語集 2.2611.0 のパッケージと、製品の独自の定義（<see cref="OwnDefinitions.Load"/>。置き換えた後の形）を読み込み、
/// 値セットの展開の上限を <see cref="MaxExpansionSize"/> に上げる（国内の大きな値セットの符号を素通りさせないため。E1、jp-core-and-firely-sdk.md 4.5）。
/// 既定の引数が製品の検証器で、引数を変えたものは対照（7.3 の T-V1〜T-V3。定義なし・上限 500・用語集なし）。
/// 結果は「誤り」（error・fatal）と「警告」に分けて返す。警告は <see cref="AllowedWarnings"/> に名指しで書いたものだけを許し、一覧にない警告だけを返す。
/// </summary>
internal static class ProductFhirValidator
{
    /// <summary>値セットの展開の上限（7.2）。</summary>
    public const int MaxExpansionSize = 200_000;

    /// <summary>
    /// 避けられない警告の許す一覧（7.2。文言の一部と理由）。製品の書き出しは誤り0件、警告はここに名指しで書いたものだけにする。
    /// 足すときは、警告の文言と、避けられない理由を書く（一覧にない警告は往復の試験を落とす）。
    /// </summary>
    private static readonly (string Fragment, string Reason)[] AllowedWarnings =
    [
        // #307 の2つ目の PR で足した。訂正の版の DocumentReference は relatesTo（replaces）で一つ前の版を「DocumentReference/{id}/_history/{版}」で指す（5.3）。
        // 版ごとの DocumentReference は同じ fullUrl で版が違う（bdl-7 が許す形）ので、検証器は Bundle の中で参照を解くときに版を見ずに同じ fullUrl の entry に当て、
        // 「自分を指している」と警告する（版2以降の DocumentReference にだけ出る。誤り0件）。版つきの参照を版ごとの entry に解けない検証器の側の限界で、
        // 書き出しの形を変えずには避けられない（relatesTo をやめると訂正の履歴が FHIR で辿れない）。
        ("refers back to itself", "訂正の版の relatesTo が同じ fullUrl の前の版を版つきで指すのを、検証器が版を見ずに自分への参照と見なす（5.3）"),
    ];

    private static readonly JsonSerializerOptions StrictFhir = new JsonSerializerOptions().ForFhir(ModelInfo.ModelInspector);

    private static readonly ConcurrentDictionary<(bool Own, int Max, bool Terminology), Lazy<Instance>> Instances = new();

    /// <summary>検証の結果。Errors は error・fatal、Warnings は許す一覧にない warning（文言と場所）。</summary>
    internal sealed record Outcome(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)
    {
        public override string ToString() => $"誤り {Errors.Count}：{string.Join(" / ", Errors)}；警告 {Warnings.Count}：{string.Join(" / ", Warnings)}";
    }

    /// <summary>リソースの JSON を検証する。厳しい読み方（ForFhir）で読めない JSON は、その理由を誤りとして返す。</summary>
    public static Outcome Validate(string json, bool loadOwnDefinitions = true, int maxExpansionSize = MaxExpansionSize, bool loadTerminology = true)
    {
        Resource resource;
        try
        {
            resource = JsonSerializer.Deserialize<Resource>(json, StrictFhir) ?? throw new JsonException("null");
        }
        catch (Exception ex) when (ex is DeserializationFailedException or JsonException)
        {
            return new Outcome([$"厳しい読み方で読めない：{ex.Message}"], []);
        }

        var instance = Get(loadOwnDefinitions, maxExpansionSize, loadTerminology);
        OperationOutcome outcome;
        lock (instance.Gate) // 検証器の内部の状態を並行の試験で共有しない
        {
            outcome = instance.Validator.Validate(resource);
        }

        var errors = new List<string>();
        var warnings = new List<string>();
        foreach (var issue in outcome.Issue)
        {
            var text = string.Create(CultureInfo.InvariantCulture, $"{issue.Details?.Text} @ {string.Join(",", issue.Expression)}");
            switch (issue.Severity)
            {
                case OperationOutcome.IssueSeverity.Error or OperationOutcome.IssueSeverity.Fatal:
                    errors.Add(text);
                    break;
                case OperationOutcome.IssueSeverity.Warning when !AllowedWarnings.Any(a => text.Contains(a.Fragment, StringComparison.Ordinal)):
                    warnings.Add(text);
                    break;
            }
        }

        return new Outcome(errors, warnings);
    }

    /// <summary>検証器の解決器で、正規URLのリソース（定義・コード体系）が引けるか。</summary>
    public static bool CanResolve(string canonicalUrl, bool loadOwnDefinitions = true, bool loadTerminology = true)
    {
        var instance = Get(loadOwnDefinitions, MaxExpansionSize, loadTerminology);
        lock (instance.Gate)
        {
            return instance.Resolver.TryResolveByCanonicalUriAsync(canonicalUrl).GetAwaiter().GetResult().Value is not null;
        }
    }

    private static Instance Get(bool own, int max, bool terminology) =>
        Instances.GetOrAdd((own, max, terminology), key => new Lazy<Instance>(() => Build(key.Own, key.Max, key.Terminology), LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    private static Instance Build(bool loadOwnDefinitions, int maxExpansionSize, bool loadTerminology)
    {
        var directory = FhirPackages.Directory;
        var files = (loadTerminology ? new[] { FhirPackages.Core, FhirPackages.JpCore, FhirPackages.Terminology } : [FhirPackages.Core, FhirPackages.JpCore])
            .Select(f => Path.Combine(directory, f)).ToArray();
        var packages = new FhirPackageSource(ModelInfo.ModelInspector, files);
        IAsyncResourceResolver source = packages;
        if (loadOwnDefinitions)
        {
            // 独自の拡張の定義は差分だけなので、スナップショットを作ってから使う（E1 と同じ）。
            var own = new InMemoryResourceResolver(OwnDefinitions.Load());
            source = new MultiResolver(packages, new SnapshotSource(new MultiResolver(own, packages)));
        }

        var resolver = new CachedResolver(source);
        var terminologyService = new LocalTerminologyService(resolver, new ValueSetExpanderSettings { MaxExpansionSize = maxExpansionSize });
        return new Instance(new Validator(resolver, terminologyService), resolver);
    }

    private sealed record Instance(Validator Validator, CachedResolver Resolver)
    {
        public object Gate { get; } = new();
    }
}
