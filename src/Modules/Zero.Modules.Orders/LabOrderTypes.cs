using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Orders;

/// <summary>検査の指示のID（orders.lab_order の行。docs/specs/lab-orders-and-nutrition-requests.md 4.2節）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<LabOrderId>))]
public readonly record struct LabOrderId : IGuidIdentifier<LabOrderId>
{
    public LabOrderId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(LabOrderId));

    public Guid Value { get; }

    public static LabOrderId From(Guid value) => new(value);

    public static LabOrderId New() => new(Guid.NewGuid());

    /// <summary>パスなどの文字列から変える。空の GUID・GUID でない値は失敗（Minimal API では 400）。</summary>
    public static bool TryParse(string? text, out LabOrderId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>検査の指示の確定した版のID（orders.lab_order_version の行）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<LabOrderVersionId>))]
public readonly record struct LabOrderVersionId : IGuidIdentifier<LabOrderVersionId>
{
    public LabOrderVersionId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(LabOrderVersionId));

    public Guid Value { get; }

    public static LabOrderVersionId From(Guid value) => new(value);

    public static LabOrderVersionId New() => new(Guid.NewGuid());

    public static bool TryParse(string? text, out LabOrderVersionId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>
/// 検査の符号（架空のマスタの lab_test.code。ZL と4桁。4.2節）。JLAC10 などの公開のコードではない（#64 の仮の方針）。本物のマスタを入れるときに書式を見直す。
/// DB の CHECK と同じ書式（末尾は \z。PR #282）。
/// </summary>
public readonly partial record struct LabTestCode
{
    /// <summary>DB の CHECK と同じ書式。</summary>
    public const string Sql = "^ZL[0-9]{4}$";

    private LabTestCode(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse([NotNullWhen(true)] string? text, out LabTestCode code)
    {
        code = text is not null && Pattern().IsMatch(text) ? new LabTestCode(text) : default;
        return code.Value is not null;
    }

    public override string ToString() => Value;

    [GeneratedRegex(@"^ZL[0-9]{4}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

/// <summary>
/// 検査の指示の進み具合（REQ-410 の4、4.3節）。列に持たず、読むときに決める。M3-03 の間は、確定して取消していない指示はすべて <see cref="Ordered"/>。
/// 検体の採取・提出（REQ-411）の値は間に足す。
/// </summary>
public enum LabOrderProgress
{
    /// <summary>指示済み。</summary>
    Ordered,

    /// <summary>結果あり（M3-04 で結果の事実から決める）。</summary>
    ResultAvailable,
}
