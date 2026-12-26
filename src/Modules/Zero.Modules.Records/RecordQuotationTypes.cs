using System.Globalization;
using System.Text.Json.Serialization;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Records;

/// <summary>引用のID（records.record_draft_quotation・record_version_quotation の行。docs/specs/record-quotations.md 5.1）。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<QuotationId>))]
public readonly record struct QuotationId : IGuidIdentifier<QuotationId>
{
    public QuotationId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(QuotationId));

    public Guid Value { get; }

    public static QuotationId From(Guid value) => new(value);

    public static QuotationId New() => new(Guid.NewGuid());

    public static bool TryParse(string? text, out QuotationId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>検査結果の値の版の行への参照（Orders の orders.lab_result の ID。record-quotations.md 4.2）。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<LabResultRef>))]
public readonly record struct LabResultRef : IGuidIdentifier<LabResultRef>
{
    public LabResultRef(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(LabResultRef));

    public Guid Value { get; }

    public static LabResultRef From(Guid value) => new(value);

    public static bool TryParse(string? text, out LabResultRef result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>検査結果の報告への参照（Orders の orders.lab_report の ID）。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<LabReportRef>))]
public readonly record struct LabReportRef : IGuidIdentifier<LabReportRef>
{
    public LabReportRef(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(LabReportRef));

    public Guid Value { get; }

    public static LabReportRef From(Guid value) => new(value);

    public static bool TryParse(string? text, out LabReportRef result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>報告と患者の結び付けへの参照（Orders の orders.lab_result_link の ID）。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<LabResultLinkRef>))]
public readonly record struct LabResultLinkRef : IGuidIdentifier<LabResultLinkRef>
{
    public LabResultLinkRef(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(LabResultLinkRef));

    public Guid Value { get; }

    public static LabResultLinkRef From(Guid value) => new(value);

    public static bool TryParse(string? text, out LabResultLinkRef result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>検査会社の参照（<c>orders.lab_result_source</c> の行の ID）。項目の符号の意味は検査会社ごとなので、文書の欄の対応（documents.md 5.2）は会社と符号の組で照らす。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<LabSourceRef>))]
public readonly record struct LabSourceRef : IGuidIdentifier<LabSourceRef>
{
    public LabSourceRef(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(LabSourceRef));

    public Guid Value { get; }

    public static LabSourceRef From(Guid value) => new(value);

    public static bool TryParse(string? text, out LabSourceRef result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>取り込めなかった訂正の参照（<c>orders.lab_result_import_rejection</c> の行の ID。documents.md 5.7 の知らせが指す）。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<LabRejectionRef>))]
public readonly record struct LabRejectionRef : IGuidIdentifier<LabRejectionRef>
{
    public LabRejectionRef(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(LabRejectionRef));

    public Guid Value { get; }

    public static LabRejectionRef From(Guid value) => new(value);

    public static bool TryParse(string? text, out LabRejectionRef result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>引用できる検査結果の値（患者の生きている結び付けの報告の、項目の今の値。record-quotations.md 4.2）。値・単位は届いた文字のまま（HZ-529）。</summary>
public sealed record QuotableLabValue(
    LabResultRef ResultId, LabReportRef ReportId, LabResultLinkRef LinkId, int LinkNo, int VersionNumber, string ItemCode, string ItemName, string ValueText, string Unit,
    DateOnly CollectedOn, DateOnly ReportedOn, LabSourceRef SourceId, string SourceName, string LabFlag, string ReferenceComparison, string CorrectionState, bool BlockedCorrection,
    string ReviewState)
{
    /// <summary>ログに値を出さない（ID だけ）。</summary>
    public override string ToString() => ResultId.ToString();
}

/// <summary>候補の1ページ。<paramref name="Truncated"/> は上限で切ったか（「ない」と読ませない）。</summary>
public sealed record QuotableLabValuePage(IReadOnlyList<QuotableLabValue> Values, bool Truncated);

/// <summary>
/// 引用した検査結果の、その患者の値としての今の状態（record-quotations.md 4.2・6.5）。<see cref="NotOfPatient"/> のほかは、報告の検査会社の名前と、
/// その患者への結び付けの番号（取り消したものを含む。引用の行の結び付けから番号を引くため）を添える。
/// </summary>
public abstract record QuotedLabValueState
{
    private QuotedLabValueState()
    {
    }

    /// <summary>その患者の報告として結び付いている、または結び付いていた値。</summary>
    public abstract record OfPatient(string SourceName, IReadOnlyDictionary<LabResultLinkRef, int> LinkNumbers, bool BlockedCorrection) : QuotedLabValueState
    {
        /// <summary>
        /// 取り込めていない訂正の ID（なければ null）。同じ中身の訂正がまた拒まれても変わらず、別の中身の訂正が届くと変わる
        /// （同じ中身の拒否のうち、いちばん古い行を指す。文書の知らせを確かめた後に、別の訂正が届いたことを見分けるため。documents.md 5.7・6.7）。
        /// </summary>
        public LabRejectionRef? BlockedRejectionId { get; init; }

        /// <summary>その患者への結び付けを最後に取り消した日時（取り消していなければ null）。</summary>
        public DateTimeOffset? LastUnlinkedAt { get; init; }

        /// <summary>
        /// 生きている結び付けで確認した医師がいるか（documents.md 6.8 の表の7）。今の値（<see cref="Current"/>）はその値の版を確認した医師、訂正された値
        /// （<see cref="Superseded"/>）はその結び付けで1回でも確認した医師で見る。結び付けが取り消された値（<see cref="Withdrawn"/>）では、いつも偽。
        /// </summary>
        public bool ReviewedOnLiveLink { get; init; }

        /// <summary>
        /// 同じ検体かもしれない別の報告の、その患者への結び付けの取消が1つでもあるか（documents.md 7.4.2 の (b)）。別の報告が結び付け直されていても真のまま。
        /// 結び付けが取り消された値（<see cref="Withdrawn"/>）では、いつも偽。
        /// </summary>
        public bool SameSpecimenUnlinkExists { get; init; }
    }

    /// <summary>今の値。</summary>
    public sealed record Current(QuotableLabValue Value, string SourceName, IReadOnlyDictionary<LabResultLinkRef, int> LinkNumbers, bool BlockedCorrection)
        : OfPatient(SourceName, LinkNumbers, BlockedCorrection);

    /// <summary>同じ報告・同じ項目に新しい版がある（結び付けは生きている）。<paramref name="CurrentResultId"/> は同じ項目の今の値（なければ null）。</summary>
    public sealed record Superseded(LabResultRef? CurrentResultId, string SourceName, IReadOnlyDictionary<LabResultLinkRef, int> LinkNumbers, bool BlockedCorrection)
        : OfPatient(SourceName, LinkNumbers, BlockedCorrection);

    /// <summary>その患者への結び付けが取り消された（別の患者に結び直されていても、その患者は返さない）。</summary>
    public sealed record Withdrawn(string SourceName, IReadOnlyDictionary<LabResultLinkRef, int> LinkNumbers, bool BlockedCorrection)
        : OfPatient(SourceName, LinkNumbers, BlockedCorrection);

    /// <summary>その患者に結び付いたことのない値、または見つからない ID（別の医療機関の ID を含む。どれかを分けない）。</summary>
    public sealed record NotOfPatient : QuotedLabValueState;
}

/// <summary>
/// 引用できる検査結果の値と、引用した値の今の状態を読む口（record-quotations.md 4.2、ADR-0052）。Records が定め、Orders が実装する（Records は Orders を
/// 参照できないため）。登録がなければ起動を止める（候補が黙って空にならないように）。権限の確かめは呼ぶ側（Records）が行う。
/// 読める範囲は要求の医療機関だけ。作業の単位のトランザクションの中で呼ぶ。
/// </summary>
public interface IQuotableLabValues
{
    /// <summary>その患者の今の値（採取日の新しい順）。期間は採取日（<paramref name="collectedBefore"/> の日は含まない）。</summary>
    Task<QuotableLabValuePage> ListCurrentAsync(PatientId patient, DateOnly? collectedFrom, DateOnly? collectedBefore, int limit, CancellationToken cancellationToken);

    /// <summary>渡した ID のすべてについて、その患者の値としての今の状態を返す。</summary>
    Task<IReadOnlyDictionary<LabResultRef, QuotedLabValueState>> GetStatesAsync(
        PatientId patient, IReadOnlyCollection<LabResultRef> ids, CancellationToken cancellationToken);
}

/// <summary>引用の符号（DB の CHECK・API と同じ一覧。record-quotations.md 5.1・6.5）。</summary>
internal static class QuotationCodes
{
    public const string PreinterviewMeasurement = "preinterview_measurement";
    public const string LabResult = "lab_result";
    public const string ObjectiveSection = "objective";

    public const string Current = "current";
    public const string Superseded = "superseded";
    public const string Withdrawn = "withdrawn";
    public const string Unknown = "unknown";

    /// <summary>その記録の患者の値でない（API の状態には出さず、409 quotation-source-not-of-patient にする）。</summary>
    public const string NotOfPatient = "not-of-patient";

    /// <summary>1つの下書き・版の引用の上限。引用の位置（外したものも番号を持つ）の上限でもある。</summary>
    public const int MaxQuotations = 100;

    public static bool IsKind(string? kind) => kind is PreinterviewMeasurement or LabResult;
}

/// <summary>引用の出所（種類と ID）。</summary>
internal readonly record struct QuotationSource(string Kind, Guid Id);

/// <summary>引用を1つの文にする書式（1か所。record-quotations.md 6.5 の FHIR の往復変換）。状態は出さない（版の中身だけ）。</summary>
internal static class QuotationText
{
    public static string Format(QuotationRow row, Func<StaffId, string?> staffName, Func<Guid, string?> labSourceName)
    {
        ArgumentNullException.ThrowIfNull(row);
        var value = row.Unit.Length == 0 ? row.ValueText : $"{row.ValueText} {row.Unit}";
        string when, by;
        if (row.MeasuredAt is { } measuredAt)
        {
            when = "測定 " + RecordStore.InJapan(measuredAt).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            by = row.RecordedBy is { } staff && staffName(staff) is { } name ? "、記録 " + name : string.Empty;
        }
        else
        {
            when = "採取 " + row.CollectedOn!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            by = labSourceName(row.SourceId) is { } name ? "、検査 " + name : string.Empty;
        }

        return $"引用：{row.ItemName} {value}（{when}{by}）";
    }
}
