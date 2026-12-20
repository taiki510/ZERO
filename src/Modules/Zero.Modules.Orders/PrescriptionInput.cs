using System.Text.Json;

namespace Zero.Modules.Orders;

/// <summary>保存の本文の行の誤り（7.2節の 400 の errors の1件）。</summary>
internal sealed record LineError(int? LineNo, string Field, string Code, int? AllowedDecimals = null);

/// <summary>保存の本文の1行を、形だけ読んだもの（マスタと照らす前）。</summary>
internal sealed record RawLine(
    int LineNo, Guid DrugReleaseId, string DrugCode, RawDose? Dose, Guid? UsageReleaseId, string? UsageCode, string? DurationKind, string? DurationValue, string Note)
{
    /// <summary>投与総量（prescription-slips.md 5.3・7.6）。送らなかった（null を含む）行は null。</summary>
    public RawTotal? Total { get; init; }
}

internal sealed record RawDose(string? Mode, string? Amount, string? Unit, string? Per, string? Substance, IReadOnlyList<(string? Timing, string? Amount)>? Doses);

/// <summary>投与総量の数（文字列で受ける）と単位の符号。形を読んだ時点で両方ある。</summary>
internal sealed record RawTotal(string Amount, string Unit);

/// <summary>
/// 保存の本文の lines を読む（docs/specs/prescriptions.md 6.7・7.2節、4.4節の読み取りの規則）。誤りは行ごとに集め、1つでもあれば何も書かない。
/// 量の値・単位・基準の一部だけの行は 400 dose-incomplete（基準・単位のない量の値は保存でも受け付けない。REQ-402 の2・10）。
/// </summary>
internal static class PrescriptionInput
{
    public const int MaxLines = 50;
    private const int MaxText = 32;

    private static readonly string[] LineKeys = ["lineNo", "drugReleaseId", "drugCode", "dose", "usageReleaseId", "usageCode", "duration", "note", "total"];

    /// <summary>投与総量の項目。基準（substance・per）は送らせない（基準は常に製剤量。prescription-slips.md 3.4）。</summary>
    private static readonly string[] TotalKeys = ["amount", "unit"];
    private static readonly string[] DoseKeys = ["mode", "amount", "unit", "per", "substance", "doses"];
    private static readonly string[] TimedKeys = ["timing", "amount"];
    private static readonly string[] DurationKeys = ["kind", "value"];

    private static bool OnlyKeys(JsonElement obj, string[] keys) =>
        obj.ValueKind == JsonValueKind.Object && obj.EnumerateObject().All(p => keys.Contains(p.Name, StringComparer.Ordinal))
        && obj.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() == obj.EnumerateObject().Count();

    private static JsonElement? Prop(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    private static string? Str(JsonElement obj, string name, List<LineError> errors, int? lineNo, string field)
    {
        if (Prop(obj, name) is not { } value)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            errors.Add(new LineError(lineNo, field, "invalid-value"));
            return null;
        }

        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            errors.Add(new LineError(lineNo, field, "invalid-value"));
            return null;
        }
    }

    /// <summary>形だけを読む。</summary>
    public static List<RawLine> ReadShape(JsonElement? lines, List<LineError> errors)
    {
        var result = new List<RawLine>();
        if (lines is not { ValueKind: JsonValueKind.Array } array)
        {
            errors.Add(new LineError(null, "lines", "invalid-value"));
            return result;
        }

        if (array.GetArrayLength() > MaxLines)
        {
            errors.Add(new LineError(null, "lines", "too-many-lines"));
            return result;
        }

        foreach (var item in array.EnumerateArray())
        {
            if (!OnlyKeys(item, LineKeys))
            {
                errors.Add(new LineError(null, "lines", "invalid-value"));
                continue;
            }

            int? lineNo = Prop(item, "lineNo") is { ValueKind: JsonValueKind.Number } n && n.TryGetInt32(out var no) && no is >= 1 and <= MaxLines ? no : null;
            if (lineNo is null)
            {
                errors.Add(new LineError(null, "lineNo", "invalid-value"));
                continue;
            }

            if (result.Any(r => r.LineNo == lineNo))
            {
                errors.Add(new LineError(lineNo, "lineNo", "duplicate-line-no"));
                continue;
            }

            var before = errors.Count;
            var drugRelease = Guid.TryParse(Str(item, "drugReleaseId", errors, lineNo, "drugReleaseId"), out var dr) && dr != Guid.Empty ? dr : (Guid?)null;
            if (drugRelease is null)
            {
                errors.Add(new LineError(lineNo, "drugReleaseId", "invalid-value"));
            }

            var drugCode = Str(item, "drugCode", errors, lineNo, "drugCode");
            if (!MasterCodeFormat.IsValid(drugCode))
            {
                errors.Add(new LineError(lineNo, "drugCode", "drug-not-in-master"));
            }

            RawDose? dose = null;
            if (Prop(item, "dose") is { } d)
            {
                if (!OnlyKeys(d, DoseKeys))
                {
                    errors.Add(new LineError(lineNo, "dose", "invalid-value"));
                }
                else
                {
                    List<(string?, string?)>? doses = null;
                    if (Prop(d, "doses") is { } ds)
                    {
                        if (ds.ValueKind != JsonValueKind.Array || ds.GetArrayLength() > 4)
                        {
                            errors.Add(new LineError(lineNo, "dose.doses", "invalid-value"));
                        }
                        else
                        {
                            doses = [];
                            var i = 0;
                            foreach (var t in ds.EnumerateArray())
                            {
                                if (!OnlyKeys(t, TimedKeys))
                                {
                                    errors.Add(new LineError(lineNo, $"doses[{i}]", "invalid-value"));
                                }
                                else
                                {
                                    doses.Add((Str(t, "timing", errors, lineNo, $"doses[{i}].timing"), Str(t, "amount", errors, lineNo, $"doses[{i}].amount")));
                                }

                                i++;
                            }
                        }
                    }

                    dose = new RawDose(Str(d, "mode", errors, lineNo, "dose.mode"), Str(d, "amount", errors, lineNo, "dose.amount"), Str(d, "unit", errors, lineNo, "dose.unit"),
                        Str(d, "per", errors, lineNo, "dose.per"), Str(d, "substance", errors, lineNo, "dose.substance"), doses);
                }
            }

            var usageReleaseText = Str(item, "usageReleaseId", errors, lineNo, "usageReleaseId");
            var usageCode = Str(item, "usageCode", errors, lineNo, "usageCode");
            Guid? usageRelease = null;
            if (usageReleaseText is not null || usageCode is not null)
            {
                usageRelease = Guid.TryParse(usageReleaseText, out var ur) && ur != Guid.Empty ? ur : null;
                if (usageRelease is null)
                {
                    errors.Add(new LineError(lineNo, "usageReleaseId", "invalid-value"));
                }

                if (!MasterCodeFormat.IsValid(usageCode))
                {
                    errors.Add(new LineError(lineNo, "usageCode", "usage-not-in-master"));
                }
            }

            string? durationKind = null;
            string? durationValue = null;
            if (Prop(item, "duration") is { } du)
            {
                if (!OnlyKeys(du, DurationKeys))
                {
                    errors.Add(new LineError(lineNo, "duration", "invalid-value"));
                }
                else
                {
                    durationKind = Str(du, "kind", errors, lineNo, "duration.kind");
                    durationValue = Str(du, "value", errors, lineNo, "duration.value") ?? "";
                    if (durationKind is not ("days" or "times"))
                    {
                        errors.Add(new LineError(lineNo, "duration.kind", "invalid-value"));
                    }
                }
            }

            // 投与総量（5.3・7.6）：数と単位の両方を文字列で送る。片方だけ・知らない項目・形の誤りは 400（量の dose-incomplete と同じ扱い。何も保存しない）。
            RawTotal? total = null;
            if (Prop(item, "total") is { } tv)
            {
                if (!OnlyKeys(tv, TotalKeys))
                {
                    errors.Add(new LineError(lineNo, "total", "invalid-value"));
                }
                else
                {
                    var totalAmount = Str(tv, "amount", errors, lineNo, "total.amount");
                    var totalUnit = Str(tv, "unit", errors, lineNo, "total.unit");
                    if (totalAmount is null || totalUnit is null)
                    {
                        errors.Add(new LineError(lineNo, "total", "total-incomplete"));
                    }
                    else
                    {
                        total = new RawTotal(totalAmount, totalUnit);
                    }
                }
            }

            var note = Prop(item, "note") is null ? "" : Str(item, "note", errors, lineNo, "note") ?? "";
            if (note.Length > 200)
            {
                errors.Add(new LineError(lineNo, "note", "too-long"));
            }
            else if (note.Contains('\0', StringComparison.Ordinal))
            {
                errors.Add(new LineError(lineNo, "note", "invalid-value"));
            }

            if (errors.Count == before)
            {
                result.Add(new RawLine(lineNo.Value, drugRelease!.Value, drugCode!, dose, usageRelease, usageCode, durationKind, durationValue, note) { Total = total });
            }
        }

        return result;
    }

    /// <summary>読み取りの結果（行・直した文字列）。</summary>
    public sealed record Parsed(List<LineRow> Lines, List<object> Normalized);

    /// <summary>マスタと照らして行にする（単位・基準・桁・時点・用法・日数）。誤りは errors に足す。</summary>
    public static Parsed Validate(IReadOnlyList<RawLine> raw, MasterIndex masters, List<LineError> errors)
    {
        var lines = new List<LineRow>();
        var normalized = new List<object>();
        foreach (var line in raw.OrderBy(l => l.LineNo))
        {
            var before = errors.Count;
            var n = line.LineNo;
            var drug = masters.Drug(line.DrugReleaseId, line.DrugCode);
            if (drug is null)
            {
                errors.Add(new LineError(n, "drugCode", "drug-not-in-master"));
                continue;
            }

            UsageRow? usage = null;
            if (line.UsageCode is not null)
            {
                usage = masters.Usage(line.UsageReleaseId, line.UsageCode);
                if (usage is null)
                {
                    errors.Add(new LineError(n, "usageCode", "usage-not-in-master"));
                }
            }

            if ((line.UsageCode is null) != (line.DurationKind is null))
            {
                // 用法と日数は揃えて送る（DB の CHECK。画面は両方が入ってから送る）
                errors.Add(new LineError(n, line.UsageCode is null ? "usageCode" : "duration", "usage-duration-incomplete"));
            }

            int? durationValue = null;
            if (line.DurationKind is not null)
            {
                if (usage is not null && usage.DurationKind != line.DurationKind)
                {
                    errors.Add(new LineError(n, "duration.kind", "duration-kind-mismatch"));
                }

                var count = PositiveCount.Parse((line.DurationValue ?? "").Length > MaxText ? "x" : line.DurationValue ?? "");
                if (count.Error is not null)
                {
                    errors.Add(new LineError(n, "duration.value", count.Error));
                }
                else
                {
                    durationValue = count.Count!.Value.Value;
                }
            }

            string? mode = null;
            decimal? amount = null;
            string? unit = null;
            string? substance = null;
            short? decimals = null;
            string? per = null;
            var timed = new List<TimedRow>();
            string? normalizedAmount = null;
            var normalizedDoses = new List<object>();
            if (line.Dose is { } dose)
            {
                var complete = dose.Mode switch
                {
                    "uniform" => dose.Amount is not null && dose.Unit is not null && dose.Per is not null && dose.Substance is not null && dose.Doses is null,
                    "per_timing" => dose.Amount is null && dose.Unit is not null && dose.Substance is not null && dose.Doses is { Count: > 0 } && (dose.Per is null or "once"),
                    _ => false,
                };
                if (!complete)
                {
                    errors.Add(new LineError(n, "dose", "dose-incomplete"));
                }
                else if (!DoseCodes.TryParseSubstance(dose.Substance, out _))
                {
                    errors.Add(new LineError(n, "dose.substance", "invalid-value"));
                }
                else if (dose.Mode == "uniform" && !DoseCodes.TryParsePer(dose.Per, out _))
                {
                    errors.Add(new LineError(n, "dose.per", "invalid-value"));
                }
                else if (drug.Unit(dose.Unit) is not { } unitRow)
                {
                    errors.Add(new LineError(n, "dose.unit", "unit-not-allowed"));
                }
                else if (unitRow.Substance != dose.Substance)
                {
                    // 画面の取り違えを黙って直さない（7.2節）
                    errors.Add(new LineError(n, "dose.substance", "dose-basis-mismatch"));
                }
                else
                {
                    mode = dose.Mode;
                    unit = unitRow.UnitCode;
                    substance = unitRow.Substance;
                    decimals = unitRow.Decimals;
                    per = dose.Mode == "uniform" ? dose.Per : "once";
                    if (dose.Mode == "uniform")
                    {
                        var parsed = DoseAmount.Parse(dose.Amount!.Length > MaxText ? "x" : dose.Amount, unitRow.Decimals);
                        normalizedAmount = parsed.Normalized;
                        if (parsed.Error is not null)
                        {
                            errors.Add(new LineError(n, "dose.amount", parsed.Error, parsed.Error == DoseParseErrors.TooManyDecimals ? unitRow.Decimals : null));
                        }
                        else
                        {
                            amount = parsed.Amount!.Value.Value;
                        }
                    }
                    else
                    {
                        for (var i = 0; i < dose.Doses!.Count; i++)
                        {
                            var (timingText, amountText) = dose.Doses[i];
                            if (!DoseCodes.TryParseTiming(timingText, out _))
                            {
                                errors.Add(new LineError(n, $"doses[{i}].timing", "invalid-timing"));
                                continue;
                            }

                            if (timed.Any(t => t.Timing == timingText))
                            {
                                errors.Add(new LineError(n, $"doses[{i}].timing", "duplicate-timing"));
                                continue;
                            }

                            if (usage is not null && !usage.Timings.Contains(timingText))
                            {
                                errors.Add(new LineError(n, $"doses[{i}].timing", "timing-not-in-usage"));
                            }

                            var parsed = DoseAmount.Parse((amountText ?? "").Length > MaxText ? "x" : amountText ?? "", unitRow.Decimals);
                            normalizedDoses.Add(new { timing = timingText, amount = parsed.Normalized });
                            if (parsed.Error is not null)
                            {
                                errors.Add(new LineError(n, $"doses[{i}].amount", parsed.Error, parsed.Error == DoseParseErrors.TooManyDecimals ? unitRow.Decimals : null));
                            }
                            else
                            {
                                timed.Add(new TimedRow(timingText!, parsed.Amount!.Value.Value));
                            }
                        }
                    }
                }
            }

            // 頓用（用法の1日の回数がない）は、分量を1回量と回数で出す（prescription-slips.md 3.5。prescriptions.md 6.7 に足した）。
            // 1日量は1回量に換算できず、日数では何回分か分からないので、保存で止める。
            if (usage is { TimesPerDay: null })
            {
                if (line.Dose is { Mode: "uniform", Per: "daily" })
                {
                    errors.Add(new LineError(n, "dose.per", "as-needed-requires-once"));
                }

                if (line.DurationKind == "days")
                {
                    errors.Add(new LineError(n, "duration.kind", "as-needed-requires-times"));
                }
            }

            // 投与総量（5.3・7.6）：本文の版のその薬の投与総量の単位だけ（1回量の単位・別の薬の単位・表示名・大文字小文字の違いは拒む）。桁は単位の桁（4.4 の規則。丸めない）。
            decimal? totalAmount = null;
            DrugTotalUnitRow? totalUnit = null;
            string? normalizedTotal = null;
            if (line.Total is { } rawTotal)
            {
                totalUnit = drug.TotalUnit(rawTotal.Unit);
                if (totalUnit is null)
                {
                    errors.Add(new LineError(n, "total.unit", "total-unit-not-allowed"));
                }
                else
                {
                    var parsed = DoseAmount.Parse(rawTotal.Amount.Length > MaxText ? "x" : rawTotal.Amount, totalUnit.Decimals);
                    normalizedTotal = parsed.Normalized;
                    if (parsed.Error is not null)
                    {
                        errors.Add(new LineError(n, "total.amount", parsed.Error, parsed.Error == DoseParseErrors.TooManyDecimals ? totalUnit.Decimals : null));
                    }
                    else
                    {
                        totalAmount = parsed.Amount!.Value.Value;
                    }
                }
            }

            if (errors.Count != before)
            {
                continue;
            }

            lines.Add(new LineRow((short)n, line.DrugReleaseId, drug.Code, drug.Name, mode, amount, unit, substance, decimals, per,
                usage is null ? null : line.UsageReleaseId, usage?.Code, line.DurationKind, durationValue, line.Note, timed)
            {
                TotalAmount = totalAmount,
                TotalUnit = totalAmount is null ? null : totalUnit!.UnitCode,
                TotalUnitDecimals = totalAmount is null ? null : totalUnit!.Decimals,
            });
            normalized.Add(new
            {
                lineNo = n,
                amount = normalizedAmount,
                doses = normalizedDoses.Count == 0 ? null : normalizedDoses,
                duration = durationValue?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                total = normalizedTotal,
            });
        }

        return new Parsed(lines, normalized);
    }
}
