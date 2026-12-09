namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 処方の項目の種類ごとの項目（JSON の名前）と、表の割り当て（#447、docs/specs/tenant-export.md 15.4）。設計メモの表を試験のデータとして書き写したもの
/// （実装の定数は読まない）。書き出しの形の試験（<see cref="TenantExportRoundTripTests"/>）・範囲の表（<see cref="TenantExportTestBase"/> の InScope）・
/// 処方の書き出し・取り込みの受入試験（Issue447 の試験）が使う。実装より先に qa が書いた。
/// </summary>
internal static class OrdersExportCatalog
{
    public const string MasterReferenceFile = "orders/master_reference.ndjson";
    public const string PrescriptionFile = "orders/prescription.ndjson";
    public const string ContentFile = "orders/prescription_content.ndjson";
    public const string LineFile = "orders/prescription_line.ndjson";
    public const string TimingFile = "orders/prescription_line_timing_dose.ndjson";
    public const string DraftFile = "orders/prescription_draft.ndjson";
    public const string VersionFile = "orders/prescription_version.ndjson";

    /// <summary>15.4 の「項目の種類」の表（ファイルは orders/&lt;名前&gt;.ndjson）。</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Keys = new Dictionary<string, string[]>
    {
        [MasterReferenceFile] = ["kind", "source", "version", "publishedOn", "contentSha256", "current"],
        [PrescriptionFile] = ["id", "patientId", "encounterId", "author", "copiedFromVersionId", "createdAt", "createRequestId"],
        [ContentFile] = ["id", "prescriptionId", "patientId", "dispensing", "complete", "createdAt", "createdBy"],
        [LineFile] =
        [
            "contentId", "lineNo", "drugMasterSource", "drugMasterVersion", "drugCode", "drugName", "doseMode", "doseAmount", "doseUnit", "doseSubstance",
            "doseUnitDecimals", "dosePer", "usageMasterSource", "usageMasterVersion", "usageCode", "durationKind", "durationValue", "note",
        ],
        [TimingFile] = ["contentId", "lineNo", "timing", "amount"],
        [DraftFile] =
            ["prescriptionId", "versionNumber", "patientId", "author", "contentId", "revision", "lastDraftedAt", "finalizedVersionId", "discardedAt", "discardedBy"],
        [VersionFile] =
        [
            "id", "prescriptionId", "patientId", "versionNumber", "supersedesVersionId", "correctionReason", "contentId", "author", "finalizedBy", "finalizedAt",
            "finalizedFromRevision", "finalizeRequestId", "patientDemographicsVersion", "acknowledgedNoteLines",
        ],
    };

    /// <summary>15.4 の項目の種類ごとの並べ方。</summary>
    public static readonly IReadOnlyDictionary<string, string[]> SortKeys = new Dictionary<string, string[]>
    {
        [MasterReferenceFile] = ["kind", "source", "version"],
        [PrescriptionFile] = ["id"],
        [ContentFile] = ["id"],
        [LineFile] = ["contentId", "lineNo"],
        [TimingFile] = ["contentId", "lineNo", "timing"],
        [DraftFile] = ["prescriptionId", "versionNumber"],
        [VersionFile] = ["prescriptionId", "versionNumber"],
    };

    /// <summary>
    /// 処方の6つの表と、書き出さない列（15.4）。版の ID（drug_release_id・usage_release_id）は書き出さず、出典と版の文字で書く（取り込み先で引き直す。
    /// 行の比較では (種類, 出典, 版) に置き換えて比べる）。content_complete・line_dose_mode・unit_decimals は、取り込みで中身・行から入れ直す列（<see cref="RebuiltColumns"/>）。
    /// </summary>
    public static readonly (string Table, string ItemType, string File, string[] NotExported)[] Tables =
    [
        ("orders.prescription", "orders.prescription", PrescriptionFile, []),
        ("orders.prescription_content", "orders.prescription_content", ContentFile, []),
        ("orders.prescription_line", "orders.prescription_line", LineFile, ["content_complete", "drug_release_id", "usage_release_id"]),
        ("orders.prescription_line_timing_dose", "orders.prescription_line_timing_dose", TimingFile, ["line_dose_mode", "unit_decimals"]),
        ("orders.prescription_draft", "orders.prescription_draft", DraftFile, []),
        ("orders.prescription_version", "orders.prescription_version", VersionFile, ["content_complete"]),
    ];

    /// <summary>書き出さないが、取り込みで同じ値に入れ直す列（行の比較では元と同じ値であることも見る）。</summary>
    public static readonly IReadOnlySet<string> RebuiltColumns = new HashSet<string>(StringComparer.Ordinal) { "content_complete", "line_dose_mode", "unit_decimals" };

    /// <summary>版の ID の列（行の比較では落とし、Issue447 の往復の試験が (種類, 出典, 版) に置き換えて比べる）。</summary>
    public static readonly IReadOnlySet<string> ReleaseIdColumns = new HashSet<string>(StringComparer.Ordinal) { "drug_release_id", "usage_release_id" };

    /// <summary>書き出さないマスタの表（15.4。行の比較では、版の ID を (種類, 出典, 版) に置き換えて元と同じことを確かめる）。</summary>
    public static readonly string[] MasterTables = ["orders.master_release", "orders.master_current", "orders.drug", "orders.drug_unit", "orders.usage"];
}
