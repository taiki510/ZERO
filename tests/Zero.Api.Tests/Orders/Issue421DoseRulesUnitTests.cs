using Zero.Modules.Orders;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 量の読み取り・換算の規則・補足の量の検出の単体の試験（#421、docs/specs/prescriptions.md 4.4・4.5節、11.1 の「量の型と規則」）。DB は使わない。
/// 規則は DoseRules の1か所にあり、規則ごとに試験を置く（REQ-402 の11・14）。変換できないときは値を出さない。
/// </summary>
public sealed class Issue421DoseRulesUnitTests
{
    private static DoseUnitCode Unit(string code) => DoseUnitCode.TryParse(code, out var u) ? u : throw new InvalidOperationException(code);

    private static DoseAmount Amount(string text, int decimals = 3) => DoseAmount.Parse(text, decimals).Amount ?? throw new InvalidOperationException(text);

    private static DoseQuantity Q(string amount, string unit, DosePer per, DoseSubstance substance = DoseSubstance.Product) => new(Amount(amount), Unit(unit), per, substance);

    private static decimal Converted(DoseConversion c) => c is DoseConversion.Converted v ? v.Quantity.Amount.Value : throw new Xunit.Sdk.XunitException($"変換できなかった：{c}");

    private static string Reason(DoseConversion c) => c is DoseConversion.NotConvertible n ? n.Reason : throw new Xunit.Sdk.XunitException($"変換できてしまった：{c}");

    [Theory]
    [Trait("Req", "REQ-402-4")]
    [Trait("Req", "REQ-402-12")]
    [InlineData("1.5", 1, null, "1.5")]
    [InlineData("1.25", 1, "too-many-decimals", "1.25")]
    [InlineData("1.50", 1, null, "1.50")]
    [InlineData("１．５", 1, null, "1.5")]
    [InlineData("　1.5 ", 1, null, "1.5")]
    [InlineData("1,5", 1, "comma-not-allowed", "1,5")]
    [InlineData("1，000", 1, "comma-not-allowed", "1，000")]
    [InlineData("0", 1, "not-positive", "0")]
    [InlineData("0.0", 1, "not-positive", "0.0")]
    [InlineData("-1", 1, "not-a-number", "-1")]
    [InlineData("+1", 1, "not-a-number", "+1")]
    [InlineData("1e2", 1, "not-a-number", "1e2")]
    [InlineData(".5", 1, "not-a-number", ".5")]
    [InlineData("", 1, "not-a-number", "")]
    [InlineData("1234567", 1, "not-a-number", "1234567")]
    [InlineData("1.5\n", 1, "not-a-number", "1.5\n")]
    public void REQ402_4_12_DoseAmount_Parse_follows_the_reading_rules_and_never_rounds(string text, int decimals, string? error, string normalized)
    {
        var r = DoseAmount.Parse(text, decimals);
        Assert.Equal(error, r.Error);
        Assert.Equal(normalized, r.Normalized);
        Assert.Equal(error is null, r.Amount is not null);
    }

    [Theory]
    [Trait("Req", "REQ-402-4")]
    [InlineData("28", null)]
    [InlineData("２８", null)]
    [InlineData("０", "not-a-positive-integer")]
    [InlineData("1.0", "not-a-positive-integer")]
    [InlineData("1000", "not-a-positive-integer")]
    [InlineData("7,0", "comma-not-allowed")]
    public void REQ402_4_PositiveCount_Parse_accepts_only_1_to_999(string text, string? error) => Assert.Equal(error, PositiveCount.Parse(text).Error);

    [Fact]
    [Trait("Req", "REQ-402-11")]
    public void REQ402_11_DailyFromOnce_multiplies_by_the_times_per_day_and_a_prn_usage_is_not_convertible()
    {
        Assert.Equal(4.5m, Converted(DoseRules.DailyFromOnce(Q("1.5", "tablet", DosePer.Once), 3, 1)));
        Assert.Equal(DoseRules.UsageHasNoDailyCount, Reason(DoseRules.DailyFromOnce(Q("1.5", "tablet", DosePer.Once), null, 1)));
        var daily = (DoseConversion.Converted)DoseRules.DailyFromOnce(Q("1.5", "tablet", DosePer.Once), 3, 1);
        Assert.Equal(DosePer.Daily, daily.Quantity.Per); // 基準を変えた値として返す（黙って片方を別の基準として使わない）
    }

    [Fact]
    [Trait("Req", "REQ-402-14")]
    public void REQ402_14_DailyFromTimed_is_not_convertible_when_the_amounts_vary_and_multiplies_when_they_are_equal()
    {
        static TimedDoses T(params int[] a) => new(Unit("unit"), DoseSubstance.Product,
            a.Select((x, i) => new TimedDose((UsageTiming)i, Amount(x.ToString(System.Globalization.CultureInfo.InvariantCulture), 0))).ToList());
        Assert.Equal(DoseRules.VariesByTiming, Reason(DoseRules.DailyFromTimed(T(6, 4, 8), 0)));
        Assert.Equal(18m, Converted(DoseRules.DailyFromTimed(T(6, 6, 6), 0)));
    }

    [Fact]
    [Trait("Req", "REQ-402-11")]
    public void REQ402_11_OnceFromDaily_divides_only_when_exact_and_within_the_unit_decimals()
    {
        Assert.Equal(1.5m, Converted(DoseRules.OnceFromDaily(Q("4.5", "tablet", DosePer.Daily), 3, 1)));
        Assert.Equal(DoseRules.NotExactlyDivisible, Reason(DoseRules.OnceFromDaily(Q("1", "tablet", DosePer.Daily), 3, 1)));
        Assert.Equal(DoseRules.NotExactlyDivisible, Reason(DoseRules.OnceFromDaily(Q("1", "tablet", DosePer.Daily), 4, 1))); // 0.25 は小数1桁に収まらない（丸めない）
        Assert.Equal(DoseRules.UsageHasNoDailyCount, Reason(DoseRules.OnceFromDaily(Q("3", "tablet", DosePer.Daily), null, 1)));
    }

    [Fact]
    [Trait("Req", "REQ-402-11")]
    public void REQ402_11_IngredientFromProduct_uses_the_strength_and_is_not_convertible_without_it()
    {
        var strength = new DrugStrength(250m, Unit("mg"));
        Assert.Equal(500m, Converted(DoseRules.IngredientFromProduct(Q("2", "tablet", DosePer.Once), Unit("tablet"), strength, 0)));
        Assert.Equal(DoseRules.NoStrength, Reason(DoseRules.IngredientFromProduct(Q("2", "tablet", DosePer.Once), Unit("tablet"), null, 0)));
        Assert.Equal(DoseRules.UnitMismatch, Reason(DoseRules.IngredientFromProduct(Q("2", "capsule", DosePer.Once), Unit("tablet"), strength, 0)));
        Assert.Equal(DoseRules.NoTargetUnit, Reason(DoseRules.IngredientFromProduct(Q("2", "tablet", DosePer.Once), Unit("tablet"), strength, null))); // 13節の13
        var daily = (DoseConversion.Converted)DoseRules.IngredientFromProduct(Q("2", "tablet", DosePer.Daily), Unit("tablet"), strength, 0);
        Assert.Equal(DosePer.Daily, daily.Quantity.Per); // 入れた基準のまま（7.3節）
    }

    [Fact]
    [Trait("Req", "REQ-402-11")]
    public void REQ402_11_ProductFromIngredient_divides_by_the_strength_only_when_it_gives_whole_product_units()
    {
        var strength = new DrugStrength(250m, Unit("mg"));
        Assert.Equal(2m, Converted(DoseRules.ProductFromIngredient(Q("500", "mg", DosePer.Once, DoseSubstance.Ingredient), Unit("tablet"), strength, 1)));
        Assert.Equal(DoseRules.NotExactlyDivisible, Reason(DoseRules.ProductFromIngredient(Q("300", "mg", DosePer.Once, DoseSubstance.Ingredient), Unit("tablet"), strength, 1)));
        Assert.Equal(DoseRules.NoStrength, Reason(DoseRules.ProductFromIngredient(Q("500", "mg", DosePer.Once, DoseSubstance.Ingredient), Unit("tablet"), null, 1)));
        Assert.Equal(DoseRules.UnitMismatch, Reason(DoseRules.ProductFromIngredient(Q("500", "g", DosePer.Once, DoseSubstance.Ingredient), Unit("tablet"), strength, 1)));
    }

    [Theory]
    [Trait("Req", "REQ-402-3")]
    [InlineData("1日2錠まで", true)]
    [InlineData("２ｍｇ", true)]
    [InlineData("6単位", true)]
    [InlineData("5㎎に減量", true)]
    [InlineData("10㎖", true)]
    [InlineData("2㏄", true)]
    [InlineData("5MG", true)]
    [InlineData("5 Mg", true)]
    [InlineData("50µg", true)]
    [InlineData("1ｶﾌﾟｾﾙ", true)]
    [InlineData("0.5包", true)]
    [InlineData("2週後に", false)]
    [InlineData("腹痛時", false)]
    [InlineData("", false)]
    public void REQ402_3_NoteQuantityDetector_finds_a_number_followed_by_a_dose_unit(string note, bool expected) =>
        Assert.Equal(expected, NoteQuantityDetector.HasQuantity(note));

    [Fact]
    [Trait("Req", "REQ-402-3")]
    public void REQ402_3_NoteQuantityDetector_also_uses_the_master_unit_labels_without_treating_them_as_patterns()
    {
        Assert.True(NoteQuantityDetector.HasQuantity("3シート", ["シート"]));
        Assert.False(NoteQuantityDetector.HasQuantity("3x", [".*"])); // 表示名を正規表現として読まない（13節の19）
    }
}
