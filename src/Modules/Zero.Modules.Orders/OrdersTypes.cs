using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;

namespace Zero.Modules.Orders;

/// <summary>処方ID（orders.prescription の行。docs/specs/prescriptions.md 4.2節）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<PrescriptionId>))]
public readonly record struct PrescriptionId : IGuidIdentifier<PrescriptionId>
{
    public PrescriptionId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(PrescriptionId));

    public Guid Value { get; }

    public static PrescriptionId From(Guid value) => new(value);

    public static PrescriptionId New() => new(Guid.NewGuid());

    /// <summary>パスなどの文字列から変える。空の GUID・GUID でない値は失敗（Minimal API では 400）。</summary>
    public static bool TryParse(string? text, out PrescriptionId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>処方の確定した版のID（orders.prescription_version の行）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<PrescriptionVersionId>))]
public readonly record struct PrescriptionVersionId : IGuidIdentifier<PrescriptionVersionId>
{
    public PrescriptionVersionId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(PrescriptionVersionId));

    public Guid Value { get; }

    public static PrescriptionVersionId From(Guid value) => new(value);

    public static PrescriptionVersionId New() => new(Guid.NewGuid());

    public static bool TryParse(string? text, out PrescriptionVersionId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>処方箋の発行の ID（orders.prescription_slip の行。docs/specs/prescription-slips.md 5.4）。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<PrescriptionSlipId>))]
public readonly record struct PrescriptionSlipId : IGuidIdentifier<PrescriptionSlipId>
{
    public PrescriptionSlipId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(PrescriptionSlipId));

    public Guid Value { get; }

    public static PrescriptionSlipId From(Guid value) => new(value);

    public static PrescriptionSlipId New() => new(Guid.NewGuid());

    public static bool TryParse(string? text, out PrescriptionSlipId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>医薬品・用法のマスタの版のID（orders.master_release の行。prescriptions.md 3.2節）。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<MasterReleaseId>))]
public readonly record struct MasterReleaseId : IGuidIdentifier<MasterReleaseId>
{
    public MasterReleaseId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(MasterReleaseId));

    public Guid Value { get; }

    public static MasterReleaseId From(Guid value) => new(value);

    public static MasterReleaseId New() => new(Guid.NewGuid());

    public static bool TryParse(string? text, out MasterReleaseId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>マスタの符号（英数字と _、1〜32文字。prescriptions.md 4.2節・13節の20）の書式。</summary>
internal static partial class MasterCodeFormat
{
    /// <summary>DB の CHECK と同じ書式（末尾は \z。PR #282）。</summary>
    public const string Sql = "^[A-Za-z0-9_]{1,32}$";

    [GeneratedRegex(@"^[A-Za-z0-9_]{1,32}\z", RegexOptions.CultureInvariant)]
    public static partial Regex Pattern();

    public static bool IsValid([NotNullWhen(true)] string? text) => text is not null && Pattern().IsMatch(text);
}

/// <summary>医薬品の符号（マスタの drug.code）。</summary>
public readonly record struct DrugCode
{
    private DrugCode(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse(string? text, out DrugCode code)
    {
        code = MasterCodeFormat.IsValid(text) ? new DrugCode(text) : default;
        return code.Value is not null;
    }

    public override string ToString() => Value;
}

/// <summary>用法の符号（マスタの usage.code）。</summary>
public readonly record struct UsageCode
{
    private UsageCode(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse(string? text, out UsageCode code)
    {
        code = MasterCodeFormat.IsValid(text) ? new UsageCode(text) : default;
        return code.Value is not null;
    }

    public override string ToString() => Value;
}

/// <summary>量の単位の符号（マスタの drug_unit.unit_code。例 tablet・mg・unit）。</summary>
public readonly record struct DoseUnitCode
{
    private DoseUnitCode(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse(string? text, out DoseUnitCode code)
    {
        code = MasterCodeFormat.IsValid(text) ? new DoseUnitCode(text) : default;
        return code.Value is not null;
    }

    public override string ToString() => Value;
}

/// <summary>
/// 投与総量の単位の符号（マスタの drug_total_unit.unit_code。例 kit・g・sheet。prescription-slips.md 3.4・5.2）。<see cref="DoseUnitCode"/> と同じ書式の別の型にして、
/// 1回量・1日量の単位と投与総量の単位を取り違えて渡す誤りをコンパイルで止める。
/// </summary>
public readonly record struct TotalUnitCode
{
    private TotalUnitCode(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse(string? text, out TotalUnitCode code)
    {
        code = MasterCodeFormat.IsValid(text) ? new TotalUnitCode(text) : default;
        return code.Value is not null;
    }

    public override string ToString() => Value;
}

/// <summary>処方の下書きの種類（Records が記録の確定の前に数える。prescriptions.md 4.2節の IEncounterOpenOrderDrafts）。</summary>
public enum OrderDraftKind
{
    Prescription,
}

/// <summary>
/// 受付の確定した処方の事実（BillingLink が BL-4・BL-5 で使う。prescriptions.md 4.2節）。中身は持たない。
/// </summary>
/// <param name="CurrentVersions">今の確定版（訂正されていない版で、取消していない処方の版）の ID。</param>
/// <param name="LastFinalizedAt">最後に確定した時刻（DB の時刻）。確定した処方がなければ null。</param>
public sealed record EncounterPrescriptionFacts(IReadOnlyList<PrescriptionVersionId> CurrentVersions, DateTimeOffset? LastFinalizedAt)
{
    /// <summary>
    /// その受付の、取消した処方のすべての確定版の ID（prescriptions.md 15.4・15.8 の3。#540）。会計連携が「送った処方の明細の版が、すべて取消した処方の版か」を確かめる
    /// （処方の見えない取り込み先と、処方をすべて取消した受付を分けるため）。
    /// </summary>
    public IReadOnlyList<PrescriptionVersionId> CancelledVersions { get; init; } = [];

    /// <summary>最後に取消した時刻（示すためだけ。取消がなければ null）。</summary>
    public DateTimeOffset? LastCancelledAt { get; init; }
}

/// <summary>受付の確定した処方の事実を読む公開の口（読み取りだけ）。作業の単位のトランザクションの中で呼ぶ。このチケットでは型と実装だけを置き、使うのは BL-4。</summary>
public interface IEncounterPrescriptionFacts
{
    Task<EncounterPrescriptionFacts> GetAsync(EncounterId encounter, CancellationToken cancellationToken);

    /// <summary>受付の集まりの事実をまとめて読む（受付一覧の「送った後に変わった」の印。billing-link-m3.md 12.3。#431）。処方のない受付も空の集まりで返す。</summary>
    Task<IReadOnlyDictionary<EncounterId, EncounterPrescriptionFacts>> GetManyAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken);
}

/// <summary>
/// 会計連携へ渡す、今の確定版の処方1件（docs/specs/billing-medical-data.md 4.5）。下書き・破棄・訂正された版は含まない。
/// </summary>
/// <param name="Dispensing">院内・院外（outside・inside）。</param>
public sealed record FinalizedPrescriptionForBilling(
    PrescriptionId Prescription, PrescriptionVersionId Version, string Dispensing, IReadOnlyList<FinalizedPrescriptionLineForBilling> Lines);

/// <summary>
/// 確定版の処方の1行（billing-medical-data.md 4.5）。請求用コードは行が指すマスタの版の値（今の版で引き直さない。ない版は null）。
/// 変換（DoseRules）に渡す含量・製剤の単位・単位ごとの桁は、行が指す版の orders.drug・orders.drug_unit の値（BillingLink は Orders の表を読まない）。
/// </summary>
/// <param name="Route">投与経路（oral・injection・external）。</param>
/// <param name="UnitDecimals">行の薬の単位ごとの小数の桁（単位の符号 → 桁）。</param>
/// <param name="TimesPerDay">用法の1日の回数（頓用は null）。</param>
/// <param name="DurationKind">日数の種類（days・times）。</param>
public sealed record FinalizedPrescriptionLineForBilling(
    int LineNo, DrugCode Drug, string DrugName, string? ClaimCode, string Route, LineDose Dose, DrugStrength? Strength, DoseUnitCode ProductUnit,
    IReadOnlyDictionary<string, int> UnitDecimals, UsageCode Usage, int? TimesPerDay, string DurationKind, int DurationValue)
{
    /// <summary>行の薬の単位ごとの表示名（単位の符号 → 名前。行が指すマスタの版の値）。下見で職員に見せるためだけに使い、送る値には使わない（符号は画面に出さない。#543）。</summary>
    public IReadOnlyDictionary<string, string> UnitLabels { get; init; } = new Dictionary<string, string>();

    /// <summary>用法の名前（行が指すマスタの版の値）。下見で職員に見せるためだけに使う。</summary>
    public string? UsageName { get; init; }
}

/// <summary>受付の今の確定版の処方の中身を読む公開の口（BillingLink の中途データの送信が使う。billing-medical-data.md 4.5）。作業の単位のトランザクションの中で呼ぶ。</summary>
public interface IEncounterPrescriptionContents
{
    Task<IReadOnlyList<FinalizedPrescriptionForBilling>> ListCurrentFinalizedAsync(EncounterId encounter, CancellationToken cancellationToken);
}
