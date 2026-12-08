using Zero.Modules.Orders;

namespace Zero.Modules.BillingLink;

/// <summary>送る量を決めた結果。<see cref="Reason"/> があれば変換できない（<see cref="DoseConversion.NotConvertible"/> の理由）。</summary>
internal sealed record MedicalDataDose(LineDose? Dose, IReadOnlyList<string> Conversions, string? Reason);

/// <summary>
/// レセコンへ送る量の基準（docs/specs/billing-medical-data.md 4.4 の表。部品ごとに変えない1か所）。量は製剤量にそろえ、日数の用法は1日量、
/// 回数の用法（頓用）と時点ごとの量は1回量のまま送る。変換は Orders の <see cref="DoseRules"/> だけで行い、ここでは計算しない（prescriptions.md 4.4）。
/// 規則を当てる順は「1回量→1日量（DailyFromOnce）」の後に「成分量→製剤量（ProductFromIngredient）」。どちらかが変換できなければ送らない（REQ-501 の8）。
/// </summary>
internal static class MedicalDataDoseBasis
{
    public const string DailyFromOnce = "daily_from_once";
    public const string ProductFromIngredient = "product_from_ingredient";

    public static MedicalDataDose Decide(FinalizedPrescriptionLineForBilling line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line.Dose switch
        {
            UniformDose uniform => Uniform(line, uniform.Quantity),
            TimedDoses timed => Timed(line, timed),
            _ => new MedicalDataDose(null, [], DoseRules.NotApplicable),
        };
    }

    private static MedicalDataDose Uniform(FinalizedPrescriptionLineForBilling line, DoseQuantity quantity)
    {
        var conversions = new List<string>();
        if (line.DurationKind == "days")
        {
            if (quantity.Per == DosePer.Once)
            {
                if (Decimals(line, quantity.Unit) is not int decimals)
                {
                    return new MedicalDataDose(null, [], DoseRules.NoTargetUnit);
                }

                switch (DoseRules.DailyFromOnce(quantity, line.TimesPerDay, decimals))
                {
                    case DoseConversion.Converted c:
                        quantity = c.Quantity;
                        conversions.Add(DailyFromOnce);
                        break;
                    case DoseConversion.NotConvertible n:
                        return new MedicalDataDose(null, [], n.Reason);
                }
            }
        }
        else if (quantity.Per == DosePer.Daily)
        {
            // 頓用（回数の用法）の1日量は1回量に割れない（4.4 の表の2行目）。1日の回数がない用法の理由で返す。
            return new MedicalDataDose(null, [], line.TimesPerDay is null ? DoseRules.UsageHasNoDailyCount : DoseRules.NotApplicable);
        }

        if (quantity.Substance == DoseSubstance.Ingredient)
        {
            if (Decimals(line, line.ProductUnit) is not int productDecimals)
            {
                return new MedicalDataDose(null, [], DoseRules.NoTargetUnit);
            }

            switch (DoseRules.ProductFromIngredient(quantity, line.ProductUnit, line.Strength, productDecimals))
            {
                case DoseConversion.Converted c:
                    quantity = c.Quantity;
                    conversions.Add(ProductFromIngredient);
                    break;
                case DoseConversion.NotConvertible n:
                    return new MedicalDataDose(null, [], n.Reason);
            }
        }

        return new MedicalDataDose(new UniformDose(quantity), conversions, null);
    }

    private static MedicalDataDose Timed(FinalizedPrescriptionLineForBilling line, TimedDoses timed)
    {
        if (line.DurationKind != "days" || timed.Doses.Count == 0)
        {
            return new MedicalDataDose(null, [], DoseRules.NotApplicable);
        }

        if (timed.Substance == DoseSubstance.Product)
        {
            return new MedicalDataDose(timed, [], null); // 時点ごとの1回量のまま（足して1日量にしない。REQ-402 の14）
        }

        if (Decimals(line, line.ProductUnit) is not int productDecimals)
        {
            return new MedicalDataDose(null, [], DoseRules.NoTargetUnit);
        }

        var doses = new List<TimedDose>(timed.Doses.Count);
        foreach (var dose in timed.Doses)
        {
            switch (DoseRules.ProductFromIngredient(new DoseQuantity(dose.Amount, timed.Unit, DosePer.Once, DoseSubstance.Ingredient), line.ProductUnit, line.Strength, productDecimals))
            {
                case DoseConversion.Converted c:
                    doses.Add(new TimedDose(dose.Timing, c.Quantity.Amount));
                    break;
                case DoseConversion.NotConvertible n:
                    return new MedicalDataDose(null, [], n.Reason);
            }
        }

        return new MedicalDataDose(new TimedDoses(line.ProductUnit, DoseSubstance.Product, doses), [ProductFromIngredient], null);
    }

    private static int? Decimals(FinalizedPrescriptionLineForBilling line, DoseUnitCode unit) =>
        unit.Value is { } code && line.UnitDecimals.TryGetValue(code, out var decimals) ? decimals : null;
}
