namespace Zero.Kernel.Fhir;

/// <summary>
/// 製品の正規URL（canonical URL）の正本（docs/specs/fhir-interchange.md 4.2、ADR-0040）。
/// 識別子の名前空間・コード体系・拡張の URL は、すべてこの <see cref="Base"/> から組み立てる。
/// 製品のコード（src/）の中で、この値の文字列を書いてよいのはこのファイルだけ（T-U1）。独自の定義の JSON は <c>{canonicalBase}</c> の印で書き、読み込むときに置き換える。
/// 正規URLは製品の版ごとに1つで、医療機関や環境で変えない（変わると同じ ZERO の書き出しが別のコード体系に見える。ADR-0004）。
/// </summary>
public static class ZeroFhirCanonical
{
    /// <summary>
    /// 製品の名前とリポジトリの公開（区分3。#77）が決まるまでの仮の値。<c>.invalid</c> のまま公開しない（T-U2）。
    /// 変えるときは T-U2 の試験を同時に直す（オーナーの判断 #77 を根拠に書く）。
    /// </summary>
    public const string Base = "https://zero-emr.invalid/fhir";

    /// <summary>識別子の名前空間（<c>/sid/</c>）の土台。const の連結で使う。</summary>
    public const string SidBase = Base + "/sid/";

    /// <summary>作業の識別子などの名前空間（<c>/NamingSystem/</c>）の土台。</summary>
    public const string NamingSystemBase = Base + "/NamingSystem/";

    /// <summary>コード体系（<c>/CodeSystem/</c>）の土台。</summary>
    public const string CodeSystemBase = Base + "/CodeSystem/";

    /// <summary>構造の定義・拡張（<c>/StructureDefinition/</c>）の土台。</summary>
    public const string StructureDefinitionBase = Base + "/StructureDefinition/";

    /// <summary>識別子の名前空間の URL。</summary>
    public static string Sid(string name) => SidBase + name;

    /// <summary>NamingSystem の形の名前空間の URL（作業の識別子。今の値の形を保つため）。</summary>
    public static string NamingSystem(string name) => NamingSystemBase + name;

    /// <summary>コード体系の URL。</summary>
    public static string CodeSystem(string name) => CodeSystemBase + name;

    /// <summary>構造の定義（拡張）の URL。</summary>
    public static string StructureDefinition(string name) => StructureDefinitionBase + name;
}
