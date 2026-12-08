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

/// <summary>処方の下書きの種類（Records が記録の確定の前に数える。prescriptions.md 4.2節の IEncounterOpenOrderDrafts）。</summary>
public enum OrderDraftKind
{
    Prescription,
}

/// <summary>
/// 受付の確定した処方の事実（BillingLink が BL-4・BL-5 で使う。prescriptions.md 4.2節）。中身は持たない。
/// </summary>
/// <param name="CurrentVersions">今の確定版（訂正されていない版）の ID。</param>
/// <param name="LastFinalizedAt">最後に確定した時刻（DB の時刻）。確定した処方がなければ null。</param>
public sealed record EncounterPrescriptionFacts(IReadOnlyList<PrescriptionVersionId> CurrentVersions, DateTimeOffset? LastFinalizedAt);

/// <summary>受付の確定した処方の事実を読む公開の口（読み取りだけ）。作業の単位のトランザクションの中で呼ぶ。このチケットでは型と実装だけを置き、使うのは BL-4。</summary>
public interface IEncounterPrescriptionFacts
{
    Task<EncounterPrescriptionFacts> GetAsync(EncounterId encounter, CancellationToken cancellationToken);
}
