using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Zero.Modules.Orders;

// 量の型と、読み取り・変換の規則（docs/specs/prescriptions.md 4.3〜4.5節、REQ-402 の2・3・4・10〜14、オーナー判断 #57）。
// 量は素の decimal・string で受け渡さない。基準（1回量か1日量か、製剤量か成分量か）のない量の値は型として作れない。
// 量の上限・相互作用・禁忌・重複の判定は持たない（4.6節、オーナー判断 #59）。ここにあるのは形式の検査と、決まった式の換算だけ。

/// <summary>1回量か1日量か。DB 'once'・'daily'。</summary>
public enum DosePer
{
    Once,
    Daily,
}

/// <summary>製剤量か成分量か。DB 'product'・'ingredient'。</summary>
public enum DoseSubstance
{
    Product,
    Ingredient,
}

/// <summary>服用の時点。DB 'morning'・'noon'・'evening'・'bedtime'。</summary>
public enum UsageTiming
{
    Morning,
    Noon,
    Evening,
    Bedtime,
}

/// <summary>量の型の DB・API の符号。</summary>
public static class DoseCodes
{
    public static string Of(DosePer per) => per switch
    {
        DosePer.Once => "once",
        DosePer.Daily => "daily",
        _ => throw new ArgumentOutOfRangeException(nameof(per), per, null),
    };

    public static string Of(DoseSubstance substance) => substance switch
    {
        DoseSubstance.Product => "product",
        DoseSubstance.Ingredient => "ingredient",
        _ => throw new ArgumentOutOfRangeException(nameof(substance), substance, null),
    };

    public static string Of(UsageTiming timing) => timing switch
    {
        UsageTiming.Morning => "morning",
        UsageTiming.Noon => "noon",
        UsageTiming.Evening => "evening",
        UsageTiming.Bedtime => "bedtime",
        _ => throw new ArgumentOutOfRangeException(nameof(timing), timing, null),
    };

    public static bool TryParsePer(string? text, out DosePer per)
    {
        (var ok, per) = text switch
        {
            "once" => (true, DosePer.Once),
            "daily" => (true, DosePer.Daily),
            _ => (false, DosePer.Once),
        };
        return ok;
    }

    public static bool TryParseSubstance(string? text, out DoseSubstance substance)
    {
        (var ok, substance) = text switch
        {
            "product" => (true, DoseSubstance.Product),
            "ingredient" => (true, DoseSubstance.Ingredient),
            _ => (false, DoseSubstance.Product),
        };
        return ok;
    }

    public static bool TryParseTiming(string? text, out UsageTiming timing)
    {
        (var ok, timing) = text switch
        {
            "morning" => (true, UsageTiming.Morning),
            "noon" => (true, UsageTiming.Noon),
            "evening" => (true, UsageTiming.Evening),
            "bedtime" => (true, UsageTiming.Bedtime),
            _ => (false, UsageTiming.Morning),
        };
        return ok;
    }
}

/// <summary>
/// 量の値（正の数）。生成は <see cref="Parse"/>（画面から来た文字列）か <see cref="TryCreate"/>（桁を確かめる）だけ。素の decimal から桁を確かめずに作る公開の口はない（4.3節）。
/// 整数部は 10 桁まで（DB の numeric(14,4)）、小数部は 4 桁まで。
/// </summary>
public readonly record struct DoseAmount
{
    /// <summary>DB の列（numeric(14,4)）に収まる上限。</summary>
    private const decimal Limit = 10_000_000_000m;

    private DoseAmount(decimal value) => Value = value;

    public decimal Value { get; }

    /// <summary>
    /// 画面から来た文字列を読む（4.4節の読み取りの規則）。前後の空白を除き、全角の数字と全角の「．」を半角に直し、「,」を含めば拒む。
    /// 形が数でない・0・単位の小数の桁（<paramref name="decimals"/>）を超える値は、丸めずに理由の符号を返す。
    /// </summary>
    public static DoseAmountParse Parse(string text, int decimals)
    {
        ArgumentNullException.ThrowIfNull(text);
        var normalized = NumberText.Normalize(text);
        if (NumberText.HasComma(normalized))
        {
            return new DoseAmountParse(null, DoseParseErrors.CommaNotAllowed, normalized, decimals);
        }

        if (normalized.Length > 32 || !NumberText.DecimalShape().IsMatch(normalized))
        {
            return new DoseAmountParse(null, DoseParseErrors.NotANumber, normalized, decimals);
        }

        var value = decimal.Parse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        if (value == 0m)
        {
            return new DoseAmountParse(null, DoseParseErrors.NotPositive, normalized, decimals);
        }

        if (Scale(value) > decimals)
        {
            return new DoseAmountParse(null, DoseParseErrors.TooManyDecimals, normalized, decimals);
        }

        return new DoseAmountParse(new DoseAmount(value), null, normalized, decimals);
    }

    /// <summary>計算した値・DB から読んだ値から作る。正で、小数の桁が <paramref name="decimals"/> 以内で、上限に収まるときだけ作れる（丸めない）。</summary>
    public static bool TryCreate(decimal value, int decimals, out DoseAmount amount)
    {
        if (value > 0m && value < Limit && Scale(value) <= Math.Min(decimals, 4))
        {
            amount = new DoseAmount(value);
            return true;
        }

        amount = default;
        return false;
    }

    /// <summary>末尾の0を除いた小数部の桁数。</summary>
    internal static int Scale(decimal value)
    {
        var normalized = value / 1.000000000000000000000000000000000m;
        return (decimal.GetBits(normalized)[3] >> 16) & 0xFF;
    }

    /// <summary>末尾の0を付けない正規の10進の表記（7.3節）。</summary>
    public override string ToString() => (Value / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);
}

/// <summary>量の文字列の読み取りの結果。値か、理由の符号（<see cref="DoseParseErrors"/>）。Normalized は全角を直した文字列（画面に返す。REQ-402 の12）。</summary>
public sealed record DoseAmountParse(DoseAmount? Amount, string? Error, string Normalized, int AllowedDecimals);

/// <summary>日数・回数（1〜999 の整数）。</summary>
public readonly record struct PositiveCount
{
    private PositiveCount(int value) => Value = value;

    public int Value { get; }

    /// <summary>4.4節の読み取りの規則（日数・回数）。</summary>
    public static PositiveCountParse Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var normalized = NumberText.Normalize(text);
        if (NumberText.HasComma(normalized))
        {
            return new PositiveCountParse(null, DoseParseErrors.CommaNotAllowed, normalized);
        }

        if (!NumberText.CountShape().IsMatch(normalized))
        {
            return new PositiveCountParse(null, DoseParseErrors.NotAPositiveInteger, normalized);
        }

        return new PositiveCountParse(new PositiveCount(int.Parse(normalized, NumberStyles.None, CultureInfo.InvariantCulture)), null, normalized);
    }

    /// <summary>DB から読んだ値から作る（1〜999 でなければ失敗）。</summary>
    public static bool TryCreate(int value, out PositiveCount count)
    {
        count = value is >= 1 and <= 999 ? new PositiveCount(value) : default;
        return value is >= 1 and <= 999;
    }

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>日数・回数の読み取りの結果。</summary>
public sealed record PositiveCountParse(PositiveCount? Count, string? Error, string Normalized);

/// <summary>読み取りの理由の符号（API の errors[].code。4.4節）。</summary>
public static class DoseParseErrors
{
    public const string CommaNotAllowed = "comma-not-allowed";
    public const string NotANumber = "not-a-number";
    public const string NotPositive = "not-positive";
    public const string TooManyDecimals = "too-many-decimals";
    public const string NotAPositiveInteger = "not-a-positive-integer";
}

internal static partial class NumberText
{
    /// <summary>前後の半角・全角の空白を除き、全角の数字と全角の「．」を半角に直す（ほかの全角の文字は直さない）。</summary>
    public static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.Trim(' ', '　'))
        {
            builder.Append(c switch
            {
                >= '０' and <= '９' => (char)('0' + (c - '０')),
                '．' => '.',
                _ => c,
            });
        }

        return builder.ToString();
    }

    public static bool HasComma(string text) => text.Contains(',', StringComparison.Ordinal) || text.Contains('，', StringComparison.Ordinal);

    [GeneratedRegex(@"^(0|[1-9][0-9]{0,5})(\.[0-9]+)?\z", RegexOptions.CultureInvariant)]
    public static partial Regex DecimalShape();

    [GeneratedRegex(@"^[1-9][0-9]{0,2}\z", RegexOptions.CultureInvariant)]
    public static partial Regex CountShape();
}

/// <summary>基準つきの量（数値・単位・1回量か1日量か・製剤量か成分量か）。4つのどれも欠けた値は作れない。</summary>
public readonly record struct DoseQuantity(DoseAmount Amount, DoseUnitCode Unit, DosePer Per, DoseSubstance Substance);

/// <summary>
/// 投与総量（注射・外用の薬の、処方全体で交付する量。prescription-slips.md 3.4、ADR-0056 の決定3）。基準は常に製剤量。
/// 1回量・1日量（<see cref="DoseQuantity"/>）とは別の型にして、1回量・1日量の引数に投与総量を渡す誤りをコンパイルで止める（3.4 の C を採らない）。
/// </summary>
public readonly record struct TotalQuantity(DoseAmount Amount, TotalUnitCode Unit);

/// <summary>投与総量の要る薬か（prescription-slips.md 3.4）。行が指す版の薬の投与経路で決める（行の版に投与総量の単位があるかでは決めない。臨床安全の S3・R6）。</summary>
public static class TotalQuantityRules
{
    /// <summary>投与経路が注射（injection）か外用（external）なら要る。保存（complete）・確定・印刷が、この1つの関数で決める。</summary>
    public static bool IsRequired(string route) => route is "injection" or "external";

    /// <summary>投与総量のない行の理由の符号（確定の 400 prescription-incomplete と review の blocking。7.6）。</summary>
    public const string Missing = "total-quantity-missing";
}

/// <summary>時点ごとの量の1つ（時点ごとの量は常に1回量）。</summary>
public readonly record struct TimedDose(UsageTiming Timing, DoseAmount Amount);

/// <summary>処方の1行の量。一律の量か、時点ごとの量（REQ-402 の13）。</summary>
public abstract record LineDose;

/// <summary>一律の量。</summary>
public sealed record UniformDose(DoseQuantity Quantity) : LineDose;

/// <summary>時点ごとの量。同じ行の時点の単位・基準は1つで、1回量（Per = Once）。</summary>
public sealed record TimedDoses(DoseUnitCode Unit, DoseSubstance Substance, IReadOnlyList<TimedDose> Doses) : LineDose;

/// <summary>薬の含量（製剤の単位1つあたりの成分の量と単位）。</summary>
public sealed record DrugStrength(decimal Amount, DoseUnitCode Unit);

/// <summary>変換の結果。値か「変換できない」（理由）。黙って片方の値を別の基準として使わない（REQ-402 の11）。</summary>
public abstract record DoseConversion
{
    /// <summary>変換できた。</summary>
    public sealed record Converted(DoseQuantity Quantity) : DoseConversion;

    /// <summary>変換できない。理由の符号（<see cref="DoseRules"/> の定数）。</summary>
    public sealed record NotConvertible(string Reason) : DoseConversion;
}

/// <summary>
/// 1回量と1日量、製剤量と成分量の換算の規則（4.4節。一か所）。確定前の確認（REQ-404 の5）・処方箋・会計連携は、どれもこの結果を使い、自分で計算しない。
/// 計算は decimal で行い、変換した値は変換の先の単位の桁に収まるときだけ出す（丸めない）。
/// </summary>
public static class DoseRules
{
    public const string UsageHasNoDailyCount = "usage-has-no-daily-count";
    public const string VariesByTiming = "varies-by-timing";
    public const string NotExactlyDivisible = "not-exactly-divisible";
    public const string NoStrength = "no-strength";
    public const string UnitMismatch = "unit-mismatch";
    public const string NoTargetUnit = "no-target-unit";
    public const string NotApplicable = "not-applicable";

    /// <summary>1回量 × 用法の1日の回数 → 1日量。頓用（回数なし）は変換できない。</summary>
    public static DoseConversion DailyFromOnce(DoseQuantity once, int? timesPerDay, int unitDecimals)
    {
        if (once.Per != DosePer.Once)
        {
            return new DoseConversion.NotConvertible(NotApplicable);
        }

        if (timesPerDay is not int times || times < 1)
        {
            return new DoseConversion.NotConvertible(UsageHasNoDailyCount);
        }

        return DoseAmount.TryCreate(once.Amount.Value * times, unitDecimals, out var daily)
            ? new DoseConversion.Converted(once with { Amount = daily, Per = DosePer.Daily })
            : new DoseConversion.NotConvertible(NotExactlyDivisible);
    }

    /// <summary>時点ごとの量 → 1日量。全部同じならその量 × 時点の数、違えば変換できない（REQ-402 の14：1日量の欄に値を入れず、時点ごとの量を並べる）。</summary>
    public static DoseConversion DailyFromTimed(TimedDoses doses, int unitDecimals)
    {
        ArgumentNullException.ThrowIfNull(doses);
        if (doses.Doses.Count == 0 || doses.Doses.Select(d => d.Amount.Value).Distinct().Count() != 1)
        {
            return new DoseConversion.NotConvertible(VariesByTiming);
        }

        return DoseAmount.TryCreate(doses.Doses[0].Amount.Value * doses.Doses.Count, unitDecimals, out var daily)
            ? new DoseConversion.Converted(new DoseQuantity(daily, doses.Unit, DosePer.Daily, doses.Substance))
            : new DoseConversion.NotConvertible(NotExactlyDivisible);
    }

    /// <summary>1日量 ÷ 用法の1日の回数 → 1回量。割り切れない、または単位の桁に収まらなければ変換できない。</summary>
    public static DoseConversion OnceFromDaily(DoseQuantity daily, int? timesPerDay, int unitDecimals)
    {
        if (daily.Per != DosePer.Daily)
        {
            return new DoseConversion.NotConvertible(NotApplicable);
        }

        if (timesPerDay is not int times || times < 1)
        {
            return new DoseConversion.NotConvertible(UsageHasNoDailyCount);
        }

        return ExactQuotient(daily.Amount.Value, times, unitDecimals) is { } once
            ? new DoseConversion.Converted(daily with { Amount = once, Per = DosePer.Once })
            : new DoseConversion.NotConvertible(NotExactlyDivisible);
    }

    /// <summary>
    /// 製剤量 × 含量 → 成分量（入れた基準（1回量・1日量）のまま）。含量がなければ変換できない。単位が製剤の単位でなければ変換できない。
    /// 成分量の単位がその薬の単位にない（<paramref name="ingredientDecimals"/> が null）ときは no-target-unit（13節の13）。
    /// </summary>
    public static DoseConversion IngredientFromProduct(DoseQuantity product, DoseUnitCode productUnit, DrugStrength? strength, int? ingredientDecimals)
    {
        if (product.Substance != DoseSubstance.Product)
        {
            return new DoseConversion.NotConvertible(NotApplicable);
        }

        if (strength is null)
        {
            return new DoseConversion.NotConvertible(NoStrength);
        }

        if (product.Unit != productUnit)
        {
            return new DoseConversion.NotConvertible(UnitMismatch);
        }

        if (ingredientDecimals is not int decimals)
        {
            return new DoseConversion.NotConvertible(NoTargetUnit);
        }

        return DoseAmount.TryCreate(product.Amount.Value * strength.Amount, decimals, out var ingredient)
            ? new DoseConversion.Converted(new DoseQuantity(ingredient, strength.Unit, product.Per, DoseSubstance.Ingredient))
            : new DoseConversion.NotConvertible(NotExactlyDivisible);
    }

    /// <summary>
    /// 成分量 ÷ 含量 → 製剤量（入れた基準のまま）。含量がなければ・単位が含量の単位でなければ変換できない。
    /// 製剤の単位の数が整数にならない（例 300mg ÷ 250mg）ときは割り切れないとして値を出さない（製剤を割るかどうかは医師が決めることで、換算で作らない。11.1節の例）。
    /// </summary>
    public static DoseConversion ProductFromIngredient(DoseQuantity ingredient, DoseUnitCode productUnit, DrugStrength? strength, int productDecimals)
    {
        if (ingredient.Substance != DoseSubstance.Ingredient)
        {
            return new DoseConversion.NotConvertible(NotApplicable);
        }

        if (strength is null)
        {
            return new DoseConversion.NotConvertible(NoStrength);
        }

        if (ingredient.Unit != strength.Unit)
        {
            return new DoseConversion.NotConvertible(UnitMismatch);
        }

        return ExactQuotient(ingredient.Amount.Value, strength.Amount, 0) is { } count && DoseAmount.TryCreate(count.Value, productDecimals, out var product)
            ? new DoseConversion.Converted(new DoseQuantity(product, productUnit, ingredient.Per, DoseSubstance.Product))
            : new DoseConversion.NotConvertible(NotExactlyDivisible);
    }

    /// <summary>a ÷ b が割り切れ、結果が decimals の桁に収まるときだけその値。</summary>
    private static DoseAmount? ExactQuotient(decimal a, decimal b, int decimals)
    {
        if (b <= 0m)
        {
            return null;
        }

        var q = a / b;
        if (q * b != a)
        {
            return null;
        }

        return DoseAmount.TryCreate(q, decimals, out var result) ? result : null;
    }
}

/// <summary>
/// 補足の自由記述に、数字と量の単位の並びがあるかを見る（4.5節、REQ-402 の3）。量の妥当性は判断しない。
/// 補足と単位の語を NFKC で正規化し、大文字と小文字を区別せずに比べる。正規表現を使わずに比べる（マスタの表示名をそのまま式にしない。13節の19）。
/// 正規化は検出のためだけに使い、保存する補足の文字は変えない。
/// </summary>
public static class NoteQuantityDetector
{
    /// <summary>固定の単位の語（4.5節の3）。</summary>
    public static readonly IReadOnlyList<string> FixedUnitWords =
        ["mg", "g", "kg", "μg", "mcg", "mL", "L", "cc", "錠", "カプセル", "包", "単位", "U", "滴", "枚", "本", "吸入", "噴霧", "個"];

    public static bool HasQuantity(string note) => HasQuantity(note, []);

    public static bool HasQuantity(string note, IEnumerable<string> masterUnitLabels)
    {
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(masterUnitLabels);
        if (note.Length == 0)
        {
            return false;
        }

        var words = FixedUnitWords.Concat(masterUnitLabels)
            .Select(w => w.Normalize(NormalizationForm.FormKC).Trim())
            .Where(w => w.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(w => w.Length)
            .ToList();
        var text = note.Normalize(NormalizationForm.FormKC);
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsAsciiDigit(text[i]) || (i > 0 && char.IsAsciiDigit(text[i - 1])))
            {
                continue;
            }

            // 数字（小数を含む）の終わりまで進める
            var j = i;
            while (j < text.Length && char.IsAsciiDigit(text[j]))
            {
                j++;
            }

            if (j + 1 < text.Length && text[j] == '.' && char.IsAsciiDigit(text[j + 1]))
            {
                j++;
                while (j < text.Length && char.IsAsciiDigit(text[j]))
                {
                    j++;
                }
            }

            while (j < text.Length && (text[j] == ' ' || text[j] == '\t'))
            {
                j++;
            }

            var rest = text.AsSpan(j);
            foreach (var word in words)
            {
                if (rest.StartsWith(word, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
