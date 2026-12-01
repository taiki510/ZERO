using System.Text.Json.Serialization;

namespace Zero.Kernel.Identifiers;

/// <summary>
/// 医療機関ID（NFR-015 の3）。素の Guid で受け渡さない。空の GUID は拒む（<see cref="IGuidIdentifier{TSelf}"/>）。
/// </summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<TenantId>))]
public readonly record struct TenantId : IGuidIdentifier<TenantId>
{
    public TenantId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(TenantId));

    public Guid Value { get; }

    public static TenantId From(Guid value) => new(value);

    public static TenantId New() => new(Guid.NewGuid());

    /// <summary>パスなどの文字列から変える。空の GUID・GUID でない値は失敗（Minimal API では 400）。</summary>
    public static bool TryParse(string? text, out TenantId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}
