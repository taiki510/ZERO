namespace Zero.Modules.Orders;

/// <summary>行がマスタの今の版で使えるか（7.3節の availability。REQ-403 の3）。</summary>
internal static class Availability
{
    public const string Ok = "ok";
    public const string DrugUnavailable = "drug-unavailable";
    public const string UsageUnavailable = "usage-unavailable";
    public const string ReleaseOutdated = "release-outdated";
}

/// <summary>
/// 行の読み（7.3節）と、確定前の確認（review。4.4節の DoseRules の結果だけで作る）と、行がマスタで使えるかの判定。
/// 1つの要求の中で読んだマスタの行（行が指す版と今の版）だけを使う。
/// </summary>
internal sealed class MasterIndex
{
    private readonly Dictionary<(Guid, string), DrugRow> _drugs;
    private readonly Dictionary<(Guid, string), UsageRow> _usages;
    private readonly Dictionary<Guid, ReleaseRow> _releases;
    private readonly IReadOnlyList<string> _unitLabels;

    private MasterIndex(CurrentReleases current, IEnumerable<DrugRow> drugs, IEnumerable<UsageRow> usages, IEnumerable<ReleaseRow> releases, IReadOnlyList<string> unitLabels)
    {
        Current = current;
        _drugs = drugs.ToDictionary(d => (d.ReleaseId, d.Code));
        _usages = usages.ToDictionary(u => (u.ReleaseId, u.Code));
        _releases = releases.ToDictionary(r => r.Id);
        _unitLabels = unitLabels;
    }

    public CurrentReleases Current { get; }

    /// <summary>行が指す版と、今の版の同じ符号の行を読む。</summary>
    public static async Task<MasterIndex> LoadAsync(PrescriptionStore store, IEnumerable<LineRow> lines, CancellationToken ct)
    {
        var list = lines.ToList();
        var current = await store.CurrentReleasesAsync(ct);
        var drugReleases = list.Select(l => l.DrugReleaseId).ToHashSet();
        if (current.Drug is not null)
        {
            drugReleases.Add(current.Drug.Id);
        }

        var usageReleases = list.Where(l => l.UsageReleaseId is not null).Select(l => l.UsageReleaseId!.Value).ToHashSet();
        if (current.Usage is not null)
        {
            usageReleases.Add(current.Usage.Id);
        }

        var drugs = list.Count == 0 ? [] : await store.DrugsAsync(drugReleases, list.Select(l => l.DrugCode).ToList(), ct);
        var usageCodes = list.Where(l => l.UsageCode is not null).Select(l => l.UsageCode!).ToList();
        var usages = usageCodes.Count == 0 ? [] : await store.UsagesAsync(usageReleases, usageCodes, ct);
        var releases = await store.ReleasesAsync(drugReleases.Concat(usageReleases).ToList(), ct);
        var labels = await store.CurrentUnitLabelsAsync(current.Drug?.Id, ct);
        return new MasterIndex(current, drugs, usages, releases, labels);
    }

    public DrugRow? Drug(Guid release, string code) => _drugs.GetValueOrDefault((release, code));

    public UsageRow? Usage(Guid? release, string? code) => release is null || code is null ? null : _usages.GetValueOrDefault((release.Value, code));

    /// <summary>補足の量の検出（4.5節）。</summary>
    public bool NoteHasQuantity(string note) => NoteQuantityDetector.HasQuantity(note, _unitLabels);

    // ---- 今の版と同じ内容か（6.4節の3） ----

    /// <summary>
    /// 薬が同じ内容か。投与総量の単位の集まり（符号・表示名・桁）が同じことも求める（prescription-slips.md 5.2）。集まりが違えば、行は元の版を指したまま写り、
    /// 元の版の単位の投与総量を持ったまま「今の版で使えない」の印が付く（今の版の単位で黙って読み替えない）。
    /// </summary>
    private static bool SameDrug(DrugRow a, DrugRow b, string? unit) =>
        a.Code == b.Code && a.Name == b.Name && a.NameKana == b.NameKana && a.ProductUnit == b.ProductUnit && a.StrengthAmount == b.StrengthAmount
        && a.StrengthUnit == b.StrengthUnit && a.Route == b.Route && b.Available
        && (unit is null || (a.Unit(unit) is { } ua && b.Unit(unit) is { } ub && ua == ub))
        && a.TotalUnits.OrderBy(u => u.UnitCode, StringComparer.Ordinal).SequenceEqual(b.TotalUnits.OrderBy(u => u.UnitCode, StringComparer.Ordinal));

    private static bool SameUsage(UsageRow a, UsageRow b) =>
        a.Code == b.Code && a.Name == b.Name && a.Timings.SequenceEqual(b.Timings) && a.TimesPerDay == b.TimesPerDay && a.DurationKind == b.DurationKind && b.Available;

    /// <summary>
    /// 写すときの行：薬・単位・用法が今の版に同じ内容で（使える状態で）あれば今の版を指し、なければ元の版を指したまま写す（6.4節の3）。
    /// </summary>
    public LineRow Repoint(LineRow line)
    {
        var result = line;
        if (Current.Drug is { } cd && line.DrugReleaseId != cd.Id && Drug(line.DrugReleaseId, line.DrugCode) is { } old
            && Drug(cd.Id, line.DrugCode) is { } now && SameDrug(old, now, line.DoseUnit))
        {
            result = result with { DrugReleaseId = cd.Id };
        }

        if (Current.Usage is { } cu && line.UsageReleaseId is { } ur && ur != cu.Id && Usage(ur, line.UsageCode) is { } oldUsage
            && Usage(cu.Id, line.UsageCode) is { } nowUsage && SameUsage(oldUsage, nowUsage))
        {
            result = result with { UsageReleaseId = cu.Id };
        }

        return result;
    }

    /// <summary>
    /// 行が今の版で確定できるか（6.3節の5と同じ判定）。<paramref name="asCandidate"/> は写す元の候補の行で、写せば今の版を指す行（同じ内容）は ok とする。
    /// </summary>
    public string AvailabilityOf(LineRow line, bool asCandidate = false)
    {
        var target = asCandidate ? Repoint(line) : line;
        var drug = DrugState(target);
        if (drug != Availability.Ok)
        {
            return drug;
        }

        return target.UsageCode is null ? Availability.Ok : UsageState(target);
    }

    private string DrugState(LineRow line)
    {
        if (Current.Drug is not { } current)
        {
            return Availability.ReleaseOutdated;
        }

        var now = Drug(current.Id, line.DrugCode);
        if (line.DrugReleaseId == current.Id)
        {
            return now is { Available: true } ? Availability.Ok : Availability.DrugUnavailable;
        }

        return now is { Available: false } ? Availability.DrugUnavailable : Availability.ReleaseOutdated;
    }

    private string UsageState(LineRow line)
    {
        if (Current.Usage is not { } current)
        {
            return Availability.ReleaseOutdated;
        }

        var now = Usage(current.Id, line.UsageCode);
        if (line.UsageReleaseId == current.Id)
        {
            return now is { Available: true } ? Availability.Ok : Availability.UsageUnavailable;
        }

        return now is { Available: false } ? Availability.UsageUnavailable : Availability.ReleaseOutdated;
    }

    // ---- 揃っているか（5.3節の DB で守れないもの） ----

    /// <summary>
    /// 行が揃っているか：量・用法・日数（時点ごとの量なら用法の時点のすべて）があり、投与総量の要る薬（注射・外用）なら投与総量がある
    /// （prescription-slips.md 3.4・7.6。保存の complete・確定・M3-12c の印刷が、この判定と <see cref="TotalMissing"/> を使う）。
    /// </summary>
    public bool IsComplete(LineRow line) => IsDoseComplete(line) && TotalMissing(line) is null;

    /// <summary>
    /// 投与総量が要るのにない行の、その理由の細目（ない・要らない行は null）。要るかは行が指す版の薬の投与経路で決める（行の版に単位があるかでは決めない。3.4 の S3）。
    /// 医師が原因を取り違えて訂正を繰り返さないよう（3.4 の R9）、次の3つに分ける。
    /// <list type="bullet">
    /// <item><c>not-entered</c>：行の版の薬に投与総量の単位がある。医師が入れていない。</item>
    /// <item><c>reselect-current-drug</c>：行の版の薬に単位はないが、今の版の同じ薬にはある。今の版の薬を選び直して入れる（古い版を指す行。3.4）。</item>
    /// <item><c>master-update-required</c>：今の版の同じ薬にも単位がない（2026.12.4 を読み込む前の環境など）。医師の入力では直せず、マスタの更新が要る。</item>
    /// </list>
    /// </summary>
    public string? TotalMissing(LineRow line)
    {
        var drug = Drug(line.DrugReleaseId, line.DrugCode);
        if (drug is null)
        {
            // 行の薬はマスタの外部キーで守られている。読めないなら「要る」の側に倒す（止まる向き）。
            return line.TotalAmount is null ? TotalCauses.MasterUpdateRequired : null;
        }

        if (!drug.TotalRequired || line.TotalAmount is not null)
        {
            return null;
        }

        if (drug.TotalUnits.Count > 0)
        {
            return TotalCauses.NotEntered;
        }

        return Current.Drug is { } current && Drug(current.Id, line.DrugCode) is { TotalUnits.Count: > 0 }
            ? TotalCauses.ReselectCurrentDrug
            : TotalCauses.MasterUpdateRequired;
    }

    /// <summary>投与総量のない理由の細目の文（確定の 400 の行ごとに返す。画面は細目の符号から自分の文を出す。prescriptions.md 7.2、3.4 の R9）。</summary>
    public static string TotalMissingMessage(string cause) => cause switch
    {
        TotalCauses.NotEntered => "投与総量（製剤量）を入れてください。",
        TotalCauses.ReselectCurrentDrug => "古い版のマスタの薬です。今の版の薬を選び直して、投与総量を入れてください。",
        _ => "医薬品マスタにこの薬の投与総量の単位がありません。マスタの更新が要ります（管理者に連絡してください）。処方を直しても確定できません。",
    };

    /// <summary>投与総量の欠けの細目の符号（確定の 400 の totalQuantityCause。3.4 の R9）。</summary>
    public static class TotalCauses
    {
        public const string NotEntered = "not-entered";
        public const string ReselectCurrentDrug = "reselect-current-drug";
        public const string MasterUpdateRequired = "master-update-required";
    }

    /// <summary>行の投与総量を型に戻す（DB の値は CHECK と外部キーで守られているので、戻せなければ不具合）。ない行は null。</summary>
    public static TotalQuantity? TotalOf(LineRow line)
    {
        if (line.TotalAmount is not decimal amount)
        {
            return null;
        }

        return TotalUnitCode.TryParse(line.TotalUnit, out var unit) && line.TotalUnitDecimals is short decimals && DoseAmount.TryCreate(amount, decimals, out var value)
            ? new TotalQuantity(value, unit)
            : throw new InvalidOperationException("処方の行の投与総量を読めません。");
    }

    /// <summary>量・用法・日数（時点ごとの量なら用法の時点のすべて）が揃っているか（投与総量は見ない。<see cref="TotalMissing"/> と組んで <see cref="IsComplete"/>）。</summary>
    public bool IsDoseComplete(LineRow line)
    {
        if (line.DoseMode is null || line.UsageCode is null || line.DurationValue is null)
        {
            return false;
        }

        if (line.DoseMode == "per_timing")
        {
            var usage = Usage(line.UsageReleaseId, line.UsageCode);
            return usage is not null && line.Timed.Count > 0 && usage.Timings.Length > 0
                && line.Timed.Select(t => t.Timing).ToHashSet().SetEquals(usage.Timings);
        }

        return true;
    }

    // ---- 読み（7.3節） ----

    public object LineJson(LineRow line, string? availability)
    {
        var drug = Drug(line.DrugReleaseId, line.DrugCode);
        var drugRelease = _releases.GetValueOrDefault(line.DrugReleaseId);
        var usage = Usage(line.UsageReleaseId, line.UsageCode);
        var usageRelease = line.UsageReleaseId is { } ur ? _releases.GetValueOrDefault(ur) : null;
        var result = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["lineNo"] = (int)line.LineNo,
            ["drugReleaseId"] = line.DrugReleaseId,
            ["drugCode"] = line.DrugCode,
            ["drugName"] = line.DrugName,
            ["drugSource"] = drugRelease?.Source,
            ["drugVersion"] = drugRelease?.Version,
            ["productUnit"] = drug?.ProductUnit,
            ["dose"] = DoseJson(line),
            ["unitLabel"] = drug?.Unit(line.DoseUnit)?.Label ?? line.DoseUnit,
            ["usageReleaseId"] = line.UsageReleaseId,
            ["usageCode"] = line.UsageCode,
            ["usageName"] = usage?.Name,
            ["usageSource"] = usageRelease?.Source,
            ["usageVersion"] = usageRelease?.Version,
            ["duration"] = line.DurationKind is null ? null : new { kind = line.DurationKind, value = line.DurationValue!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            ["note"] = line.Note,
            // 投与総量（prescription-slips.md 5.3・7.6）。ない行は null。totalRequired・totalUnits は行が指す版の薬の値（画面が投与総量の欄を出すか、単位の選びに使う。17.11）
            ["total"] = TotalJson(line, drug),
            ["totalRequired"] = drug?.TotalRequired ?? false,
            ["totalUnits"] = (drug?.TotalUnits ?? []).Select(u => new { code = u.UnitCode, label = u.Label, decimals = (int)u.Decimals }).ToList(),
        };
        if (availability is not null)
        {
            result["availability"] = availability;
        }

        return result;
    }

    private static string Text(decimal value) => (value / 1.000000000000000000000000000000000m).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>行の投与総量（amount・unit・unitLabel。量と同じく文字列。換算しない）。ない行は null。</summary>
    private static object? TotalJson(LineRow line, DrugRow? drug) => TotalOf(line) is { } total
        ? new { amount = total.Amount.ToString(), unit = total.Unit.Value, unitLabel = drug?.TotalUnit(total.Unit.Value)?.Label ?? total.Unit.Value }
        : null;

    private static object? DoseJson(LineRow line) => line.DoseMode switch
    {
        "uniform" => new { mode = "uniform", amount = Text(line.DoseAmount!.Value), unit = line.DoseUnit, per = line.DosePer, substance = line.DoseSubstance },
        "per_timing" => new
        {
            mode = "per_timing",
            unit = line.DoseUnit,
            per = "once",
            substance = line.DoseSubstance,
            doses = line.Timed.Select(t => new { timing = t.Timing, amount = Text(t.Amount) }).ToList(),
        },
        _ => null,
    };

    // ---- 確定前の確認（7.3節の review。REQ-404 の5、REQ-402 の14） ----

    public object ReviewJson(LineRow line, string availability)
    {
        var blocking = new List<string>();
        if (!IsDoseComplete(line))
        {
            blocking.Add("incomplete");
        }

        var totalMissing = TotalMissing(line);
        if (totalMissing is not null)
        {
            blocking.Add(TotalQuantityRules.Missing);
        }

        if (availability != Availability.Ok)
        {
            blocking.Add("master-entry-unavailable");
        }

        var drug = Drug(line.DrugReleaseId, line.DrugCode);
        var usage = Usage(line.UsageReleaseId, line.UsageCode);
        var (once, daily, ingredient) = drug is null ? (Missing("incomplete"), Missing("incomplete"), Missing("incomplete")) : Conversions(line, drug, usage);
        // 投与総量は換算も比べもせず、入れた値をそのまま並べる（1日量・日数の隣に置いて医師が食い違いに気づけるように。3.4・7.6。臨床安全の R5）
        var total = TotalOf(line) is { } t ? new { amount = t.Amount.ToString(), unitLabel = drug?.TotalUnit(t.Unit.Value)?.Label ?? t.Unit.Value } : null;
        return new
        {
            lineNo = (int)line.LineNo,
            once,
            daily,
            ingredient,
            total,
            totalRequired = drug?.TotalRequired ?? false,
            totalQuantityCause = totalMissing,
            noteHasQuantity = NoteHasQuantity(line.Note),
            blocking,
        };
    }

    private static object Missing(string reason) => new { notConvertible = reason };

    private static object Quantity(DoseQuantity q, DrugRow drug, bool entered) => new
    {
        amount = q.Amount.ToString(),
        unit = q.Unit.Value,
        unitLabel = drug.Unit(q.Unit.Value)?.Label ?? q.Unit.Value,
        per = DoseCodes.Of(q.Per),
        substance = DoseCodes.Of(q.Substance),
        entered,
    };

    private static object FromConversion(DoseConversion conversion, DrugRow drug) => conversion switch
    {
        DoseConversion.Converted c => Quantity(c.Quantity, drug, entered: false),
        DoseConversion.NotConvertible n => Missing(n.Reason),
        _ => throw new InvalidOperationException(),
    };

    /// <summary>行の量を型に戻す（DB の値は CHECK と外部キーで守られているので、戻せなければ不具合）。</summary>
    public static LineDose? DoseOf(LineRow line)
    {
        if (line.DoseMode is null)
        {
            return null;
        }

        if (!DoseUnitCode.TryParse(line.DoseUnit, out var unit) || !DoseCodes.TryParseSubstance(line.DoseSubstance, out var substance) || line.DoseUnitDecimals is not short decimals)
        {
            throw new InvalidOperationException("処方の行の量を読めません。");
        }

        if (line.DoseMode == "per_timing")
        {
            var doses = line.Timed.Select(t => DoseCodes.TryParseTiming(t.Timing, out var timing) && DoseAmount.TryCreate(t.Amount, decimals, out var amount)
                ? new TimedDose(timing, amount)
                : throw new InvalidOperationException("処方の行の時点ごとの量を読めません。")).ToList();
            return new TimedDoses(unit, substance, doses);
        }

        return DoseCodes.TryParsePer(line.DosePer, out var per) && DoseAmount.TryCreate(line.DoseAmount!.Value, decimals, out var value)
            ? new UniformDose(new DoseQuantity(value, unit, per, substance))
            : throw new InvalidOperationException("処方の行の量を読めません。");
    }

    private static (object Once, object Daily, object Ingredient) Conversions(LineRow line, DrugRow drug, UsageRow? usage)
    {
        var dose = DoseOf(line);
        if (dose is null)
        {
            return (Missing("incomplete"), Missing("incomplete"), Missing("incomplete"));
        }

        var decimals = line.DoseUnitDecimals!.Value;
        int? times = usage?.TimesPerDay;
        var productUnit = DoseUnitCode.TryParse(drug.ProductUnit, out var pu) ? pu : default;
        var strength = drug.Strength;
        int? ingredientDecimals = strength is null ? null : drug.Unit(strength.Unit.Value) is { Substance: "ingredient" } iu ? iu.Decimals : null;
        var productDecimals = drug.Unit(drug.ProductUnit)?.Decimals ?? 0;

        DoseConversion Other(DoseQuantity q) => q.Substance == DoseSubstance.Product
            ? DoseRules.IngredientFromProduct(q, productUnit, strength, ingredientDecimals)
            : DoseRules.ProductFromIngredient(q, productUnit, strength, productDecimals);

        switch (dose)
        {
            case UniformDose { Quantity: var q } when q.Per == DosePer.Once:
                return (Quantity(q, drug, true), FromConversion(DoseRules.DailyFromOnce(q, times, decimals), drug), FromConversion(Other(q), drug));
            case UniformDose { Quantity: var q }:
                return (FromConversion(DoseRules.OnceFromDaily(q, times, decimals), drug), Quantity(q, drug, true), FromConversion(Other(q), drug));
            case TimedDoses timed:
            {
                object TimedJson(IEnumerable<(UsageTiming Timing, DoseAmount Amount)> doses, DoseUnitCode unit, DoseSubstance substance, bool entered) => new
                {
                    timed = doses.Select(d => new { timing = DoseCodes.Of(d.Timing), amount = d.Amount.ToString() }).ToList(),
                    unit = unit.Value,
                    unitLabel = drug.Unit(unit.Value)?.Label ?? unit.Value,
                    per = "once",
                    substance = DoseCodes.Of(substance),
                    entered,
                };

                var once = TimedJson(timed.Doses.Select(d => (d.Timing, d.Amount)), timed.Unit, timed.Substance, true);
                var daily = FromConversion(DoseRules.DailyFromTimed(timed, decimals), drug);
                var converted = timed.Doses.Select(d => (d.Timing, Result: Other(new DoseQuantity(d.Amount, timed.Unit, DosePer.Once, timed.Substance)))).ToList();
                object ingredient = converted.FirstOrDefault(c => c.Result is DoseConversion.NotConvertible).Result is DoseConversion.NotConvertible failed
                    ? Missing(failed.Reason)
                    : TimedJson(converted.Select(c => (c.Timing, ((DoseConversion.Converted)c.Result).Quantity.Amount)),
                        ((DoseConversion.Converted)converted[0].Result).Quantity.Unit, ((DoseConversion.Converted)converted[0].Result).Quantity.Substance, false);
                return (once, daily, ingredient);
            }

            default:
                throw new InvalidOperationException();
        }
    }
}
