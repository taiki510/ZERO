using System.Text.Json.Serialization;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Orders;

/// <summary>栄養指導の依頼のID（orders.nutrition_request の行。docs/specs/lab-orders-and-nutrition-requests.md 4.2節）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<NutritionRequestId>))]
public readonly record struct NutritionRequestId : IGuidIdentifier<NutritionRequestId>
{
    public NutritionRequestId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(NutritionRequestId));

    public Guid Value { get; }

    public static NutritionRequestId From(Guid value) => new(value);

    public static NutritionRequestId New() => new(Guid.NewGuid());

    /// <summary>パスなどの文字列から変える。空の GUID・GUID でない値は失敗（Minimal API では 400）。</summary>
    public static bool TryParse(string? text, out NutritionRequestId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>栄養指導の依頼の確定した版のID（orders.nutrition_request_version の行）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<NutritionRequestVersionId>))]
public readonly record struct NutritionRequestVersionId : IGuidIdentifier<NutritionRequestVersionId>
{
    public NutritionRequestVersionId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(NutritionRequestVersionId));

    public Guid Value { get; }

    public static NutritionRequestVersionId From(Guid value) => new(value);

    public static NutritionRequestVersionId New() => new(Guid.NewGuid());

    public static bool TryParse(string? text, out NutritionRequestVersionId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}
