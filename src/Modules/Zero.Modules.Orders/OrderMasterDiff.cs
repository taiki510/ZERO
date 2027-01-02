using static Zero.Modules.Orders.OrderMasterView;

namespace Zero.Modules.Orders;

/// <summary>切り替えで中身が変わる検査を指す、使っている検査のセット。<paramref name="Changes"/> は、検査ごとの前と後。</summary>
internal sealed record AffectedLabSet(Guid Id, string Name, IReadOnlyList<string> Changes);

/// <summary>使っている（active）検査のセットと、その検査の符号（順番のとおり）。</summary>
internal sealed record ActiveLabSet(Guid Id, string Name, IReadOnlyList<string> TestCodes);

/// <summary>
/// 今の版と後の版の違い（docs/specs/order-master-loading.md 6.2節、#1668）。DB には触らない。
/// 順番：件数 → 量に効く違い（含量を最初に。件数で切らない）→ 名前か含量が変わって、名前の数と含量が合わない薬（切らない）→ セットの検査（切らない）→
/// 増えるもの（50件まで）→ 名前の違い（50件まで）。<c>all</c>（--diff-master）なら切らず、そのほかの違いも1件ずつ出す。
/// </summary>
internal static class OrderMasterDiff
{
    private const int Cut = 50;

    /// <summary>1件の違いの種類。並びの順が、件数を出す順。<see cref="LastDose"/> までが量に効く。</summary>
    private enum Change
    {
        Strength,
        ProductUnit,
        Unit,
        TotalUnit,
        Route,
        Timings,
        TimesPerDay,
        DurationKind,
        LastDose = DurationKind,
        Specimen,
        Name,
        Kana,
        ClaimCode,
        Position,
        Available,
    }

    private static string NameOf(Change change) => change switch
    {
        Change.Strength => "含量",
        Change.ProductUnit => "製剤の単位",
        Change.Unit => "量の単位",
        Change.TotalUnit => "投与総量の単位",
        Change.Route => "投与経路",
        Change.Timings => "時点",
        Change.TimesPerDay => "1日の回数",
        Change.DurationKind => "日数か回数か",
        Change.Specimen => "検体",
        Change.Name => "名前",
        Change.Kana => "カナ",
        Change.ClaimCode => "請求用コード",
        Change.Position => "位置",
        _ => "使えるか",
    };

    /// <summary>1件の前と後。<see cref="Renames"/> は、符号だけを付け替えた単位（前の符号, 後の符号）。</summary>
    private sealed record Pair<T>(T Before, T After, string Code, string Name, List<(Change Kind, string Text)> Changes, List<(string Before, string After)> Renames)
    {
        public bool Has(Change kind) => Changes.Any(c => c.Kind == kind);

        public bool HasDose => Changes.Any(c => c.Kind <= Change.LastDose);

        public string Line => $"- {Code}　{Name}：{string.Join("、", Changes.Select(c => c.Text).Concat(Renames.Select(r => $"単位の符号 {r.Before} → {r.After}")))}";
    }

    /// <summary>1つの種類の行（薬・用法・病名・修飾語・検査）を比べた結果。</summary>
    private sealed record Compared<T>(string Noun, IReadOnlyList<Pair<T>> Changed, IReadOnlyList<T> Added, IReadOnlyList<T> Removed, IReadOnlyList<Pair<T>> Stopped, IReadOnlyList<Pair<T>> Resumed);

    /// <summary>違いの全部の行。同じ中身なら「違いはありません」だけ。</summary>
    public static IReadOnlyList<string> Lines(
        string kind, MasterContent before, MasterContent after, IReadOnlyList<AffectedLabSet> sets, IReadOnlyDictionary<string, string> knownUnits, bool all)
    {
        var lines = new List<string>();
        switch (kind)
        {
            case "drug":
                var names = new NameStrengthCheck(UnitLabels(before.Drugs.Concat(after.Drugs), knownUnits));
                Write(lines, Compare("薬", before.Drugs, after.Drugs, d => d.Code, d => d.Name, d => d.Available, Drug), OrderMasterView.Drug, sets, all, names.IsMismatched,
                    after.Drugs.Count(d => d.Available && d.ClaimCode is null));
                break;
            case "usage":
                Write(lines, Compare("用法", before.Usages, after.Usages, u => u.Code, u => u.Name, u => u.Available, Usage), OrderMasterView.Usage, sets, all);
                break;
            case "disease":
                Write(lines, Compare("病名", before.Diseases, after.Diseases, d => d.Code, d => d.Name, d => d.Available, Disease), OrderMasterView.Disease, sets, all);
                Write(lines, Compare("修飾語", before.Modifiers, after.Modifiers, m => m.Code, m => m.Name, m => m.Available, Modifier), OrderMasterView.Modifier, sets, all);
                break;
            default:
                Write(lines, Compare("検査", before.LabTests, after.LabTests, t => t.Code, t => t.Name, t => t.Available, LabTest), OrderMasterView.LabTest, sets, all,
                    withoutClaimCode: after.LabTests.Count(t => t.Available && t.ClaimCode is null));
                break;
        }

        return lines;
    }

    /// <summary>
    /// 使っているセットのうち、指す検査の名前か検体が変わる・なくなる・使えなくなるもの。今の版になくて（なくなった後に）後の版に別の検査として現れる符号も入れる：
    /// セットは符号だけで検査を指すので、2回の切り替えの間にその符号が別の検査になっても、ここでしか気づけない。
    /// </summary>
    public static IReadOnlyList<AffectedLabSet> AffectedSets(IReadOnlyList<ActiveLabSet> sets, MasterContent before, MasterContent after)
    {
        var (old, next) = (before.LabTests.ToDictionary(t => t.Code, StringComparer.Ordinal), after.LabTests.ToDictionary(t => t.Code, StringComparer.Ordinal));
        string? ChangeOf(string code)
        {
            var (b, a) = (old.GetValueOrDefault(code), next.GetValueOrDefault(code));
            return (b, a) switch
            {
                (null, null) => null,
                (null, not null) => $"{code}　今の版にない → {a.Name}（検体 {Specimen(a.Specimen)}{(a.Available ? "" : "、使えない")}）",
                (not null, null) => $"{code}　{b.Name}（検体 {Specimen(b.Specimen)}） → なくなる",
                _ => Parts(b, a) is { Count: > 0 } parts ? $"{code}　{b.Name}：{string.Join("、", parts)}" : null,
            };
        }

        static List<string> Parts(MasterLabTest b, MasterLabTest a)
        {
            var parts = new List<string>();
            if (b.Name != a.Name) parts.Add($"名前 {b.Name} → {a.Name}");
            if (b.Specimen != a.Specimen) parts.Add($"検体 {Specimen(b.Specimen)} → {Specimen(a.Specimen)}");
            if (b.Available && !a.Available) parts.Add("使える → 使えなくなる");
            return parts;
        }

        return [.. sets.Select(s => new AffectedLabSet(s.Id, s.Name, [.. s.TestCodes.Select(ChangeOf).OfType<string>()])).Where(s => s.Changes.Count > 0)];
    }

    private static Compared<T> Compare<T>(
        string noun, IReadOnlyList<T> before, IReadOnlyList<T> after, Func<T, string> code, Func<T, string> name, Func<T, bool> available, Action<T, T, Pair<T>> compare)
    {
        var old = before.ToDictionary(code, StringComparer.Ordinal);
        var next = after.Select(code).ToHashSet(StringComparer.Ordinal);
        var (changed, added) = (new List<Pair<T>>(), new List<T>());
        foreach (var item in after)
        {
            if (!old.TryGetValue(code(item), out var was))
            {
                added.Add(item);
                continue;
            }

            var pair = new Pair<T>(was, item, code(item), name(was), [], []);
            compare(was, item, pair);
            if (available(was) != available(item))
            {
                pair.Changes.Add((Change.Available, available(item) ? "使えるようになる" : "使えなくなる"));
            }

            if (pair.Changes.Count > 0 || pair.Renames.Count > 0)
            {
                changed.Add(pair);
            }
        }

        return new Compared<T>(noun, changed, added, [.. before.Where(b => !next.Contains(code(b)))],
            [.. changed.Where(c => available(c.Before) && !available(c.After))], [.. changed.Where(c => !available(c.Before) && available(c.After))]);
    }

    private static void Write<T>(
        List<string> lines, Compared<T> result, Func<T, string> row, IReadOnlyList<AffectedLabSet> sets, bool all, Func<T, bool>? mismatched = null, int? withoutClaimCode = null)
    {
        var (noun, changed) = (result.Noun, result.Changed);

        // ---- 件数 ----
        lines.Add($"増える{noun}：{Number(result.Added.Count)} 件");
        lines.Add($"なくなる{noun}：{Number(result.Removed.Count)} 件");
        lines.Add($"使えなくなる{noun}：{Number(result.Stopped.Count)} 件");
        if (result.Resumed.Count > 0)
        {
            lines.Add($"使えるようになる{noun}：{Number(result.Resumed.Count)} 件");
        }

        foreach (var kind in Enum.GetValues<Change>().Distinct().Where(k => k != Change.Available))
        {
            if (changed.Count(p => p.Has(kind)) is > 0 and var count)
            {
                lines.Add($"{NameOf(kind)}が違う{noun}：{Number(count)} 件");
            }
        }

        if (withoutClaimCode is > 0 and var missing)
        {
            lines.Add($"請求用コードのない、使える{noun}（後の版）：{Number(missing)} 件（会計へ送るときに止まります）");
        }

        // ---- 量に効く違い（切らない。含量の違うものを最初に） ----
        var dose = changed.Where(p => p.HasDose).OrderBy(p => p.Has(Change.Strength) ? 0 : 1).ToList();
        Section(lines, $"量に効く違いのある{noun}：{Number(dose.Count)} 件。1件ずつ、前と後を確かめてください", [.. dose.Select(p => p.Line)]);
        var renames = changed.SelectMany(p => p.Renames.Distinct()).GroupBy(r => r).OrderByDescending(g => g.Count()).ToList();
        Section(lines, "単位の符号だけの付け替え（表示・基準・桁は同じ）", [.. renames.Select(g => $"- {g.Key.Before} → {g.Key.After}：{Number(g.Count())} 件")]);

        // ---- 名前の側の誤り（申し送りの R1。切らない） ----
        if (mismatched is not null)
        {
            var wrong = changed.Where(p => (p.Has(Change.Name) || p.Has(Change.Strength)) && mismatched(p.After)).ToList();
            Section(lines, $"名前か含量が変わり、名前の数と含量が合わない{noun}：{Number(wrong.Count)} 件（正しい薬でも起きます。含量の桁と単位を確かめてください）",
                [.. wrong.Select(p => "- " + row(p.After))]);
        }

        // ---- セットの検査と、セットにない検査の検体（切らない。申し送りの R5） ----
        Section(lines, $"中身の変わる検査を指す、使っているセット：{Number(sets.Count)} つ。医師の画面には何の知らせも出ません",
            [.. sets.SelectMany(s => s.Changes.Select(c => $"- セット「{s.Name}」：{c}"))]);
        Section(lines, $"検体が違う{noun}", [.. changed.Where(p => p.Has(Change.Specimen)).Select(p => p.Line)]);

        // ---- 増えるもの（名前の数と含量が合わないものを先に） ----
        var added = result.Added.Select(a => (Item: a, Wrong: mismatched?.Invoke(a) == true)).OrderBy(a => a.Wrong ? 0 : 1).ToList();
        Limited(lines, $"増える{noun}", [.. added.Select(a => "- " + row(a.Item) + (a.Wrong ? "　←名前の数と含量が合いません" : ""))], all);

        // ---- 名前の違い（上に出したものは繰り返さない） ----
        Limited(lines, $"名前が違う{noun}{(dose.Count > 0 ? "（上に出したものを除く）" : "")}",
            [.. changed.Where(p => p.Has(Change.Name) && !p.HasDose && !p.Has(Change.Specimen)).Select(p => p.Line)], all);
        if (!all)
        {
            return;
        }

        Section(lines, $"なくなる{noun}", [.. result.Removed.Select(r => "- " + row(r))]);
        Section(lines, $"そのほかの違いのある{noun}", [.. changed.Where(p => p.Changes.Count > 0 && !p.HasDose && !p.Has(Change.Specimen) && !p.Has(Change.Name)).Select(p => p.Line)]);
    }

    private static void Section(List<string> lines, string title, IReadOnlyList<string> rows)
    {
        if (rows.Count > 0)
        {
            lines.Add("");
            lines.Add($"■ {title}：");
            lines.AddRange(rows);
        }
    }

    private static void Limited(List<string> lines, string title, IReadOnlyList<string> rows, bool all)
    {
        if (all || rows.Count <= Cut)
        {
            Section(lines, title, rows);
            return;
        }

        Section(lines, $"{title}（先の {Cut} 件）", [.. rows.Take(Cut)]);
        lines.Add($"  ほかに {Number(rows.Count - Cut)} 件。全部は --diff-master で出します。");
    }

    // ======================= 種類ごとの比べ方 =======================

    private static void Text(List<(Change, string)> changes, Change kind, string before, string after)
    {
        if (before != after)
        {
            changes.Add((kind, $"{NameOf(kind)} {before} → {after}"));
        }
    }

    private static void Drug(MasterDrug b, MasterDrug a, Pair<MasterDrug> pair)
    {
        var changes = pair.Changes;

        // 符号だけを付け替えた単位（前だけにある符号と、後だけにある符号で、表示名・基準・桁が同じ）。後の符号に読み替えてから比べる。
        var renamed = new Dictionary<DoseUnitCode, DoseUnitCode>();
        foreach (var old in b.Units.Where(u => a.Units.All(x => x.Code != u.Code)))
        {
            var same = a.Units.Where(u => b.Units.All(x => x.Code != u.Code) && u.Label == old.Label && u.Substance == old.Substance && u.Decimals == old.Decimals).ToList();
            if (same.Count == 1)
            {
                renamed[old.Code] = same[0].Code;
                pair.Renames.Add((old.Code.Value, same[0].Code.Value));
            }
        }

        DoseUnitCode Now(DoseUnitCode code) => renamed.GetValueOrDefault(code, code);

        // 含量：数・単位の符号・単位の表示のどれかが違えば、前と後を出す
        if (b.Strength?.Amount != a.Strength?.Amount || (b.Strength is { } bs && a.Strength is { } s && (Now(bs.Unit) != s.Unit || b.LabelOf(bs.Unit) != a.LabelOf(s.Unit))))
        {
            var (before, after) = (Strength(b), Strength(a));
            changes.Add((Change.Strength, before == after ? $"含量 {before}（単位の符号 {b.Strength?.Unit} → {a.Strength?.Unit}）" : $"含量 {before} → {after}"));
        }

        if (Now(b.ProductUnit) != a.ProductUnit || b.LabelOf(b.ProductUnit) != a.LabelOf(a.ProductUnit))
        {
            changes.Add((Change.ProductUnit, $"製剤の単位 {WithCode(b.LabelOf(b.ProductUnit), b.ProductUnit.Value)} → {WithCode(a.LabelOf(a.ProductUnit), a.ProductUnit.Value)}"));
        }

        Units(changes, Change.Unit, b.Units.ToDictionary(u => Now(u.Code).Value, u => Unit(u with { Code = Now(u.Code) }), StringComparer.Ordinal), a.Units.ToDictionary(u => u.Code.Value, Unit, StringComparer.Ordinal));

        var total = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var old in b.TotalUnits)
        {
            var same = a.TotalUnits.All(x => x.Code != old.Code)
                ? a.TotalUnits.Where(u => b.TotalUnits.All(x => x.Code != u.Code) && u.Label == old.Label && u.Decimals == old.Decimals).ToList()
                : [];
            var now = same.Count == 1 ? same[0].Code : old.Code;
            if (now != old.Code)
            {
                pair.Renames.Add((old.Code.Value, now.Value));
            }

            total[now.Value] = TotalUnit(old with { Code = now });
        }

        Units(changes, Change.TotalUnit, total, a.TotalUnits.ToDictionary(u => u.Code.Value, TotalUnit, StringComparer.Ordinal));
        Text(changes, Change.Route, Route(b.Route), Route(a.Route));
        Text(changes, Change.Name, b.Name, a.Name);
        Text(changes, Change.Kana, b.NameKana, a.NameKana);
        Text(changes, Change.ClaimCode, b.ClaimCode ?? "なし", a.ClaimCode ?? "なし");
    }

    private static void Units(List<(Change, string)> changes, Change kind, Dictionary<string, string> before, Dictionary<string, string> after)
    {
        foreach (var code in before.Keys.Union(after.Keys, StringComparer.Ordinal))
        {
            Text(changes, kind, before.GetValueOrDefault(code, "なし"), after.GetValueOrDefault(code, "なし"));
        }
    }

    private static void Usage(MasterUsage b, MasterUsage a, Pair<MasterUsage> pair)
    {
        Text(pair.Changes, Change.TimesPerDay, Times(b.TimesPerDay), Times(a.TimesPerDay));
        Text(pair.Changes, Change.Timings, Timings(b.Timings), Timings(a.Timings));
        Text(pair.Changes, Change.DurationKind, Duration(b.DurationKind), Duration(a.DurationKind));
        Text(pair.Changes, Change.Name, b.Name, a.Name);
    }

    private static void Disease(MasterDisease b, MasterDisease a, Pair<MasterDisease> pair)
    {
        Text(pair.Changes, Change.Name, b.Name, a.Name);
        Text(pair.Changes, Change.Kana, b.NameKana, a.NameKana);
        Text(pair.Changes, Change.ClaimCode, b.ClaimCode, a.ClaimCode);
    }

    private static void Modifier(MasterModifier b, MasterModifier a, Pair<MasterModifier> pair)
    {
        Text(pair.Changes, Change.Name, b.Name, a.Name);
        Text(pair.Changes, Change.Kana, b.NameKana, a.NameKana);
        Text(pair.Changes, Change.ClaimCode, b.ClaimCode, a.ClaimCode);
        Text(pair.Changes, Change.Position, Position(b.Position), Position(a.Position));
    }

    private static void LabTest(MasterLabTest b, MasterLabTest a, Pair<MasterLabTest> pair)
    {
        Text(pair.Changes, Change.Specimen, Specimen(b.Specimen), Specimen(a.Specimen));
        Text(pair.Changes, Change.Name, b.Name, a.Name);
        Text(pair.Changes, Change.Kana, b.NameKana, a.NameKana);
        Text(pair.Changes, Change.ClaimCode, b.ClaimCode ?? "なし", a.ClaimCode ?? "なし");
    }
}
