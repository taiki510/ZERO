using System.Text.Json.Serialization;

namespace Zero.Kernel.Identifiers;

/// <summary>
/// 利用者ID（ログインの単位。Access が持つ）。素の Guid で受け渡さない。空の GUID は拒む（<see cref="IGuidIdentifier{TSelf}"/>）。
/// </summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<UserId>))]
public readonly record struct UserId : IGuidIdentifier<UserId>
{
    public UserId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(UserId));

    public Guid Value { get; }

    public static UserId From(Guid value) => new(value);

    public static UserId New() => new(Guid.NewGuid());

    /// <summary>パスなどの文字列から変える。空の GUID・GUID でない値は失敗（Minimal API では 400）。</summary>
    public static bool TryParse(string? text, out UserId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}
