using System.Globalization;
using System.Text.Json.Serialization;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Records;

/// <summary>予診ID（records.preinterview の行。docs/specs/preinterview.md 4.3）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<PreinterviewId>))]
public readonly record struct PreinterviewId : IGuidIdentifier<PreinterviewId>
{
    public PreinterviewId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(PreinterviewId));

    public Guid Value { get; }

    public static PreinterviewId From(Guid value) => new(value);

    public static PreinterviewId New() => new(Guid.NewGuid());

    public static bool TryParse(string? text, out PreinterviewId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>予診の版のID（records.preinterview_version の行）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<PreinterviewVersionId>))]
public readonly record struct PreinterviewVersionId : IGuidIdentifier<PreinterviewVersionId>
{
    public PreinterviewVersionId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(PreinterviewVersionId));

    public Guid Value { get; }

    public static PreinterviewVersionId From(Guid value) => new(value);

    public static PreinterviewVersionId New() => new(Guid.NewGuid());

    public static bool TryParse(string? text, out PreinterviewVersionId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>測定の項目のID（records.measurement_item の行）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<MeasurementItemId>))]
public readonly record struct MeasurementItemId : IGuidIdentifier<MeasurementItemId>
{
    public MeasurementItemId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(MeasurementItemId));

    public Guid Value { get; }

    public static MeasurementItemId From(Guid value) => new(value);

    public static MeasurementItemId New() => new(Guid.NewGuid());

    public static bool TryParse(string? text, out MeasurementItemId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>
/// 測定の単位（UCUM の符号を値にした閉じた一覧。preinterview.md 3.2・4.3、ADR-0043 の決定2）。足すのはコードの変更（この列挙と DB の CHECK）だけ。
/// </summary>
public enum MeasurementUnit
{
    MillimeterOfMercury,
    PerMinute,
    DegreeCelsius,
    Centimeter,
    Kilogram,
    Percent,
    MilligramPerDeciliter,
}

/// <summary>標準の測定の種類（preinterview.md 5.2 の表）。種類ごとに単位と小数の桁が1つに決まる。</summary>
public enum StandardMeasurementKind
{
    SystolicBloodPressure,
    DiastolicBloodPressure,
    PulseRate,
    BodyTemperature,
    BodyHeight,
    BodyWeight,
    OxygenSaturation,
}

/// <summary>単位・標準の種類の符号との変換（1か所。知らない符号は読めない＝例外。黙って既定にしない）。</summary>
public static class MeasurementCodes
{
    /// <summary>DB の CHECK と同じ単位の一覧（UCUM の符号）。</summary>
    internal const string UnitSqlList = "'mm[Hg]','/min','Cel','cm','kg','%','mg/dL'";

    /// <summary>DB の CHECK と同じ標準の種類の一覧。</summary>
    internal const string StandardKindSqlList = "'systolic_bp','diastolic_bp','pulse_rate','body_temperature','body_height','body_weight','spo2'";

    public static string Code(MeasurementUnit unit) => unit switch
    {
        MeasurementUnit.MillimeterOfMercury => "mm[Hg]",
        MeasurementUnit.PerMinute => "/min",
        MeasurementUnit.DegreeCelsius => "Cel",
        MeasurementUnit.Centimeter => "cm",
        MeasurementUnit.Kilogram => "kg",
        MeasurementUnit.Percent => "%",
        MeasurementUnit.MilligramPerDeciliter => "mg/dL",
        _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, null),
    };

    public static bool TryParseUnit(string? code, out MeasurementUnit unit)
    {
        foreach (var candidate in Enum.GetValues<MeasurementUnit>())
        {
            if (string.Equals(Code(candidate), code, StringComparison.Ordinal))
            {
                unit = candidate;
                return true;
            }
        }

        unit = default;
        return false;
    }

    /// <summary>DB に保存した単位の符号を読む（CHECK で一覧の値に限られる。外れたら例外）。</summary>
    public static MeasurementUnit ParseUnit(string code) =>
        TryParseUnit(code, out var unit) ? unit : throw new InvalidOperationException("測定の単位の符号が一覧にありません。");

    public static string Code(StandardMeasurementKind kind) => kind switch
    {
        StandardMeasurementKind.SystolicBloodPressure => "systolic_bp",
        StandardMeasurementKind.DiastolicBloodPressure => "diastolic_bp",
        StandardMeasurementKind.PulseRate => "pulse_rate",
        StandardMeasurementKind.BodyTemperature => "body_temperature",
        StandardMeasurementKind.BodyHeight => "body_height",
        StandardMeasurementKind.BodyWeight => "body_weight",
        StandardMeasurementKind.OxygenSaturation => "spo2",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static bool TryParseKind(string? code, out StandardMeasurementKind kind)
    {
        foreach (var candidate in Enum.GetValues<StandardMeasurementKind>())
        {
            if (string.Equals(Code(candidate), code, StringComparison.Ordinal))
            {
                kind = candidate;
                return true;
            }
        }

        kind = default;
        return false;
    }

    /// <summary>標準の種類の既定の名前・単位・小数の桁（preinterview.md 5.2 の表。DB の CHECK も同じ組に縛る）。</summary>
    public static (string Name, MeasurementUnit Unit, short DecimalPlaces) Standard(StandardMeasurementKind kind) => kind switch
    {
        StandardMeasurementKind.SystolicBloodPressure => ("血圧（上）", MeasurementUnit.MillimeterOfMercury, 0),
        StandardMeasurementKind.DiastolicBloodPressure => ("血圧（下）", MeasurementUnit.MillimeterOfMercury, 0),
        StandardMeasurementKind.PulseRate => ("脈拍", MeasurementUnit.PerMinute, 0),
        StandardMeasurementKind.BodyTemperature => ("体温", MeasurementUnit.DegreeCelsius, 1),
        StandardMeasurementKind.BodyHeight => ("身長", MeasurementUnit.Centimeter, 1),
        StandardMeasurementKind.BodyWeight => ("体重", MeasurementUnit.Kilogram, 1),
        StandardMeasurementKind.OxygenSaturation => ("SpO2", MeasurementUnit.Percent, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>
    /// 管理栄養士が記録・閲覧できる「身長・体重」（REQ-701 の表。コードの定数。preinterview.md 8節）。医療機関が足した独自の項目は、名前が「体重」でも含めない
    /// （設定で権限を広げられないようにする。ADR-0014）。
    /// </summary>
    public static bool IsHeightOrWeight(string? standardKindCode) =>
        standardKindCode is "body_height" or "body_weight";

    /// <summary>標準の種類の単位・桁の組を縛る CHECK の式（5.2）。</summary>
    internal static string StandardPairCheckSql =>
        "standard_kind IS NULL OR (standard_kind, unit, decimal_places) IN (" + string.Join(", ", Enum.GetValues<StandardMeasurementKind>().Select(k =>
        {
            var (_, unit, places) = Standard(k);
            return $"('{Code(k)}', '{Code(unit)}', {places.ToString(CultureInfo.InvariantCulture)})";
        })) + ")";
}

/// <summary>
/// 測定値（preinterview.md 4.3）。0 以上、小数の桁は項目の桁以下（書かれた桁で数え、終わりの0も数える）、整数部は6桁まで（DB の numeric(8,2)）。
/// 丸めない。満たさなければ作れない（400）。
/// </summary>
public readonly record struct MeasurementValue
{
    private MeasurementValue(decimal value) => Value = value;

    public decimal Value { get; }

    /// <summary>
    /// JSON の数値の生の文字（例：<c>58.4</c>）から作る。指数表記・符号・先頭の0の続き・桁の多い値は失敗。<paramref name="decimalPlaces"/> は項目の小数の桁。
    /// </summary>
    public static bool TryParse(string raw, int decimalPlaces, out MeasurementValue value)
    {
        value = default;
        if (string.IsNullOrEmpty(raw) || raw.Length > 20)
        {
            return false;
        }

        var dot = raw.IndexOf('.', StringComparison.Ordinal);
        var integerPart = dot < 0 ? raw : raw[..dot];
        var fraction = dot < 0 ? string.Empty : raw[(dot + 1)..];
        if (integerPart.Length is 0 or > 6 || !integerPart.All(char.IsAsciiDigit) || (integerPart.Length > 1 && integerPart[0] == '0'))
        {
            return false;
        }

        if ((dot >= 0 && fraction.Length == 0) || !fraction.All(char.IsAsciiDigit) || fraction.Length > decimalPlaces)
        {
            return false;
        }

        if (!decimal.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        value = new MeasurementValue(parsed);
        return true;
    }

    /// <summary>DB から読んだ値（CHECK を通った値）を、項目の桁にそろえた文字にする（例：桁0の脈拍は <c>72</c>、桁1の体重は <c>58.4</c>）。</summary>
    public static string Format(decimal stored, int decimalPlaces) =>
        decimal.Round(stored, decimalPlaces).ToString("F" + decimalPlaces.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
}
