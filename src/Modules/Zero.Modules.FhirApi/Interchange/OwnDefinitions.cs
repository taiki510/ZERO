using System.Reflection;
using System.Text.Json;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using Zero.Kernel.Fhir;

namespace Zero.Modules.FhirApi.Interchange;

/// <summary>
/// ZERO 独自の定義（拡張とコード体系の2つだけ。docs/specs/fhir-interchange.md 4.3、ADR-0040）を、埋め込みの資源から読む。
/// 定義の JSON は URL の部分を <c>{canonicalBase}</c>、受け手への注意の文を <c>{receiverNotice}</c> の印で書き、
/// 読み込むときに <see cref="ZeroFhirCanonical.Base"/> と <see cref="ReceiverNotice"/> に置き換える（正規URLを1か所にするため。4.2）。
/// 置き換えた後の形が「公開できる形」で、運用者の手順 <c>--export-fhir</c> が書き出しの <c>definitions/</c> に書き、
/// 試験の部品の検証器（ProductFhirValidator）が読み込む。公開そのもの（正規URLの場所に置くこと）は #77 の後にする。
/// </summary>
internal static class OwnDefinitions
{
    /// <summary>定義の置き場所の印（URL の土台）。</summary>
    internal const string CanonicalBasePlaceholder = "{canonicalBase}";

    /// <summary>定義の置き場所の印（受け手への注意の文）。</summary>
    internal const string ReceiverNoticePlaceholder = "{receiverNotice}";

    /// <summary>
    /// 受け手への注意の文（6節の3）。書き出しの summary.json と、2つの定義の description に同じ文を書く。
    /// (1) Patient は meta.versionId が最大の版が今の版（HZ-312）、(2) status が current でない DocumentReference を診療に使わない（HZ-311）、
    /// (3) entered-in-error の記録は本文を含まず、取り消した事実だけを伝える（3.5 の甲2）。
    /// </summary>
    internal const string ReceiverNotice =
        "受け手への注意：(1) 同じ id の Patient が複数あるときは、meta.versionId が最大の版が今の版で、それより前の版を照合・登録に使わない。"
        + "(2) status が current でない DocumentReference（superseded・entered-in-error）を診療に使わない。"
        + "(3) status が entered-in-error の記録は本文を含まず、取り消した事実・版・理由・誰がいつだけを伝える。";

    private const string ResourcePrefix = "Zero.Modules.FhirApi.Interchange.Definitions.";

    private static readonly JsonSerializerOptions StrictFhir = new JsonSerializerOptions().ForFhir(ModelInfo.ModelInspector);

    private static readonly JsonSerializerOptions JsonString = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>置き換えた後の定義の JSON を、ファイル名（例 <c>CodeSystem-demographics-change-kind.json</c>）の順に返す。</summary>
    internal static IReadOnlyList<(string FileName, string Json)> LoadJson()
    {
        var assembly = typeof(OwnDefinitions).Assembly;
        var names = assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList();
        if (names.Count != 2)
        {
            throw new InvalidOperationException($"独自の定義は2つのはず（拡張とコード体系。4.3）が、{names.Count} 個ある。");
        }

        return names.Select(n => (n[ResourcePrefix.Length..], Substitute(Read(assembly, n)))).ToList();
    }

    /// <summary>置き換えた後の定義を、FHIR の厳しい読み方で読んだリソースとして返す。</summary>
    internal static IReadOnlyList<Resource> Load()
    {
        return LoadJson()
            .Select(d => JsonSerializer.Deserialize<Resource>(d.Json, StrictFhir) ?? throw new InvalidOperationException($"独自の定義 {d.FileName} を読めない。"))
            .ToList();
    }

    private static string Substitute(string json)
    {
        // 注意の文は JSON の文字列の中に入るので、JSON の文字列として書く（引用符を除いた中身）。
        var notice = JsonSerializer.Serialize(ReceiverNotice, JsonString)[1..^1];
        return json.Replace(CanonicalBasePlaceholder, ZeroFhirCanonical.Base, StringComparison.Ordinal)
                   .Replace(ReceiverNoticePlaceholder, notice, StringComparison.Ordinal);
    }

    private static string Read(Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"埋め込みの資源 {name} がない。");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
