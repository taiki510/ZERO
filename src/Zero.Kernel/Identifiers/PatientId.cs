using System.Text.Json.Serialization;

namespace Zero.Kernel.Identifiers;

/// <summary>
/// 患者ID（NFR-014 の2。Patients が持つ）。素の Guid で受け渡さない。空の GUID は拒む（<see cref="IGuidIdentifier{TSelf}"/>）。
/// </summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<PatientId>))]
public readonly record struct PatientId : IGuidIdentifier<PatientId>
{
    public PatientId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(PatientId));

    public Guid Value { get; }

    public static PatientId From(Guid value) => new(value);

    public static PatientId New() => new(Guid.NewGuid());

    /// <summary>パスなどの文字列から変える。空の GUID・GUID でない値は失敗（Minimal API では 400）。</summary>
    public static bool TryParse(string? text, out PatientId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}
