using System.Text.Json;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;

namespace Zero.Experiments.E1;

/// <summary>実験で作った ZERO 独自の定義（definitions/ の JSON）を読む。独自の拡張を付けた C 段の検証にだけ使う。</summary>
internal static class OwnDefinitions
{
    public static IReadOnlyCollection<Resource> Load()
    {
        var options = new JsonSerializerOptions().ForFhir(ModelInfo.ModelInspector);
        var folder = Path.Combine(AppContext.BaseDirectory, "definitions");
        return Directory.GetFiles(folder, "*.json")
            .Order(StringComparer.Ordinal)
            .Select(f => JsonSerializer.Deserialize<Resource>(File.ReadAllText(f), options) ?? throw new InvalidOperationException("定義を読めません。"))
            .ToList();
    }
}
