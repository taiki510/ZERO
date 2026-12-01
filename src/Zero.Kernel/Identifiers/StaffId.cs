using System.Text.Json.Serialization;

namespace Zero.Kernel.Identifiers;

/// <summary>
/// 職員ID（Access が持つ）。素の Guid で受け渡さない。空の GUID は拒む（<see cref="IGuidIdentifier{TSelf}"/>）。
/// </summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<StaffId>))]
public readonly record struct StaffId : IGuidIdentifier<StaffId>
{
    public StaffId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(StaffId));

    public Guid Value { get; }

    public static StaffId From(Guid value) => new(value);

    public static StaffId New() => new(Guid.NewGuid());

    /// <summary>パスなどの文字列から変える。空の GUID・GUID でない値は失敗（Minimal API では 400）。</summary>
    public static bool TryParse(string? text, out StaffId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}
