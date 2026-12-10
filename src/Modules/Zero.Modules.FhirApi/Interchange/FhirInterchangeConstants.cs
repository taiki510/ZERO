using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Zero.Kernel.Fhir;

namespace Zero.Modules.FhirApi.Interchange;

/// <summary>
/// 往復変換（#307、docs/specs/fhir-interchange.md 5節）で使う決まった値。正規URLの土台は <see cref="ZeroFhirCanonical"/>（Kernel の1か所）から組み立て、
/// ここに URL の土台の文字列を書かない（T-U1）。読みの口（IFhirReadPort の側）の定数は使わない（3.1 の分離。T-U3 の (d)）。
/// </summary>
internal static class FhirInterchangeConstants
{
    /// <summary>
    /// 記録の Provenance の id を作る名前から作る UUID（RFC 9562 の版5）の名前空間（5.3）。実装のときに乱数で1回作って固定した。
    /// 変えると、同じ記録の来歴の id が書き出しのたびに別の値になる（受け手が同じ来歴を2件と数える）ので変えない。
    /// </summary>
    public static readonly Guid ProvenanceIdNamespace = new("16681b0b-c654-442f-8777-7afa350a3d9e");

    /// <summary>S・O・A・P の添付の contentType（この値だけを書き、読み直しはこれと完全に一致しないものを拒む。5.3、E1 6節の5の(2)）。</summary>
    public const string SoapContentType = "text/plain;charset=UTF-8";

    public const string FhirVersion = "4.0.1";
    public const string JpCoreVersion = "1.2.0";

    public const string JpPatientProfile = "http://jpfhir.jp/fhir/core/StructureDefinition/JP_Patient";
    public const string JpPatientEcsProfile = "http://jpfhir.jp/fhir/eCS/StructureDefinition/JP_Patient_eCS";
    public const string JpDocumentReferenceProfile = "http://jpfhir.jp/fhir/core/StructureDefinition/JP_DocumentReference";

    /// <summary>JP Core の氏名の表記（漢字 IDE・カナ SYL）の拡張。</summary>
    public const string NameRepresentation = "http://hl7.org/fhir/StructureDefinition/iso21090-EN-representation";

    public const string DataOperationSystem = "http://terminology.hl7.org/CodeSystem/v3-DataOperation";
    public const string ParticipantTypeSystem = "http://terminology.hl7.org/CodeSystem/provenance-participant-type";
    public const string LoincSystem = "http://loinc.org";

    /// <summary>医師の SOAP の記録の type（LOINC 11506-3 Progress note。E1 で検証が通った符号。5.3）。</summary>
    public const string ProgressNoteCode = "11506-3";
    public const string ProgressNoteDisplay = "Progress note";

    public const string Create = "CREATE";
    public const string Update = "UPDATE";

    /// <summary>取消の Provenance の activity（5.3。検証で通った。T-P4）。</summary>
    public const string Nullify = "NULLIFY";

    /// <summary>JP-CLINS 向けに書き出せない理由：姓・名が分かれていない（5.5、ADR-0029 の決定3）。</summary>
    public const string NamePartsMissing = "name-parts-missing";

    /// <summary>添付の title（欄の見分け。この順。5.3 の ZERO の約束）。</summary>
    public static readonly IReadOnlyList<string> SoapTitles = ["S", "O", "A", "P"];

    public static string PatientUrl(string id) => ZeroFhirCanonical.Base + "/Patient/" + id;

    public static string FullUrl(string resourceType, string id) => ZeroFhirCanonical.Base + "/" + resourceType + "/" + id;

    /// <summary>版ごとの記録の Provenance の id（名前 <c>record-version/{RecordId}/{版}</c>）。</summary>
    public static Guid RecordVersionProvenanceId(Guid recordId, int version) =>
        Uuid5(ProvenanceIdNamespace, "record-version/" + recordId.ToString("D", CultureInfo.InvariantCulture) + "/" + version.ToString(CultureInfo.InvariantCulture));

    /// <summary>取消の Provenance の id（名前 <c>record-voiding/{RecordId}</c>）。</summary>
    public static Guid RecordVoidingProvenanceId(Guid recordId) =>
        Uuid5(ProvenanceIdNamespace, "record-voiding/" + recordId.ToString("D", CultureInfo.InvariantCulture));

    /// <summary>名前から作る UUID（RFC 9562 の版5）。</summary>
    private static Guid Uuid5(Guid ns, string name)
    {
        var nsBytes = ns.ToByteArray(bigEndian: true);
        var nameBytes = Encoding.UTF8.GetBytes(name);
        // RFC 9562 の版5の定義が SHA-1 を使う（ID を決まった値にするためで、暗号の用途ではない）。
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        sha1.AppendData(nsBytes);
        sha1.AppendData(nameBytes);
        var bytes = sha1.GetHashAndReset()[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }
}
