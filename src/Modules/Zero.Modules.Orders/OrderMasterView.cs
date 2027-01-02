using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Zero.Modules.Orders;

/// <summary>
/// マスタの中身の見せ方（docs/specs/order-master-loading.md 5.2節、#1668）。運用者が、読み込む前に含量・単位・桁の誤りに気づくための行を作る。
/// 文字はファイルか DB のままなので、端末に出す側（<c>OperatorText.Safe</c>）で出してよい形にする。
/// </summary>
internal static partial class OrderMasterView
{
    /// <summary>抜き取りと、合わない薬の一覧の件数。</summary>
    private const int Sampled = 20;

    public static string KindName(string kind) => kind switch
    {
        "drug" => "医薬品",
        "usage" => "用法",
        "disease" => "病名",
        "lab" => "検査",
        _ => kind,
    };

    /// <summary>件数だけの行（種類ごと）。</summary>
    public static IEnumerable<string> Counts(MasterContent content)
    {
        if (content.Drugs.Count > 0) yield return $"医薬品：{Number(content.Drugs.Count)} 件";
        if (content.Usages.Count > 0) yield return $"用法：{Number(content.Usages.Count)} 件";
        if (content.Diseases.Count > 0)
        {
            yield return $"病名：{Number(content.Diseases.Count)} 件";
            yield return $"修飾語：{Number(content.Modifiers.Count)} 件";
        }

        if (content.LabTests.Count > 0) yield return $"検査：{Number(content.LabTests.Count)} 件";
    }

    /// <summary>量のまとめ、名前の数と含量が合わない薬、抜き取り（<paramref name="all"/> なら全部の行）。</summary>
    public static IEnumerable<string> Lines(MasterContent content, IReadOnlyDictionary<string, string> knownUnits, bool all)
    {
        foreach (var line in Summary(content.Drugs))
        {
            yield return line;
        }

        var names = new NameStrengthCheck(UnitLabels(content.Drugs, knownUnits));
        var mismatched = content.Drugs.Where(names.IsMismatched).ToList();
        if (mismatched.Count > 0)
        {
            yield return $"名前の数と含量が合わない薬：{Number(mismatched.Count)} 件（正しい薬でも起きます。含量の桁と単位を確かめてください）";
            foreach (var drug in all ? mismatched : mismatched.Take(Sampled))
            {
                yield return "- " + Drug(drug);
            }

            if (!all && mismatched.Count > Sampled)
            {
                yield return $"  ほかに {Number(mismatched.Count - Sampled)} 件（--check-master に --list を付けると全部を出します）";
            }
        }

        foreach (var line in Group("医薬品", content.Drugs, Drug, all)
                     .Concat(Group("用法", content.Usages, Usage, all))
                     .Concat(Group("病名", content.Diseases, Disease, all))
                     .Concat(Group("修飾語", content.Modifiers, Modifier, all))
                     .Concat(Group("検査", content.LabTests, LabTest, all)))
        {
            yield return line;
        }
    }

    /// <summary>含量の単位ごとの件数と最小・最大、投与経路と製剤の単位の組ごとの件数。桁や単位の誤りは、ここで外れた値になりやすい。</summary>
    private static IEnumerable<string> Summary(IReadOnlyList<MasterDrug> drugs)
    {
        foreach (var unit in drugs.Where(d => d.Strength is not null).GroupBy(d => d.Strength!.Unit).OrderBy(g => g.Key.Value, StringComparer.Ordinal))
        {
            var (min, max) = (unit.Min(d => d.Strength!.Amount), unit.Max(d => d.Strength!.Amount));
            yield return $"含量の単位 {WithCode(unit.First().LabelOf(unit.Key), unit.Key.Value)}：{Number(unit.Count())} 件、最も小さい含量 {Amount(min)}、最も大きい含量 {Amount(max)}";
        }

        if (drugs.Count(d => d.Strength is null) is > 0 and var none)
        {
            yield return $"含量のない薬：{Number(none)} 件";
        }

        foreach (var group in drugs.GroupBy(d => (d.Route, d.ProductUnit)).OrderBy(g => g.Key.Route, StringComparer.Ordinal).ThenBy(g => g.Key.ProductUnit.Value, StringComparer.Ordinal))
        {
            yield return $"{Route(group.Key.Route)}・製剤の単位 {WithCode(group.First().LabelOf(group.Key.ProductUnit), group.Key.ProductUnit.Value)}：{Number(group.Count())} 件";
        }
    }

    private static IEnumerable<string> Group<T>(string name, IReadOnlyList<T> items, Func<T, string> line, bool all)
    {
        if (items.Count == 0)
        {
            yield break;
        }

        yield return all || items.Count <= Sampled ? $"{name}の全部：" : $"{name}の抜き取り（先頭と末尾を含む等間隔の {Sampled} 件）：";
        foreach (var item in all ? items : Sample(items))
        {
            yield return "- " + line(item);
        }
    }

    /// <summary>先頭と末尾を含む、等間隔の20件（20件までなら全部）。</summary>
    private static IEnumerable<T> Sample<T>(IReadOnlyList<T> items) =>
        items.Count <= Sampled ? items : Enumerable.Range(0, Sampled).Select(i => items[(int)((long)i * (items.Count - 1) / (Sampled - 1))]);

    // ======================= 1件の行 =======================

    public static string Drug(MasterDrug d) =>
        $"{d.Code}　{d.Name}　含量 {Strength(d)}　製剤の単位 {WithCode(d.LabelOf(d.ProductUnit), d.ProductUnit.Value)}　量の単位 {string.Join("・", d.Units.Select(Unit))}"
        + $"　投与総量の単位 {(d.TotalUnits.Count == 0 ? "なし" : string.Join("・", d.TotalUnits.Select(TotalUnit)))}　{Route(d.Route)}{Unavailable(d.Available)}";

    public static string Usage(MasterUsage u) =>
        $"{u.Code}　{u.Name}　時点 {Timings(u.Timings)}　1日の回数 {Times(u.TimesPerDay)}　{Duration(u.DurationKind)}{Unavailable(u.Available)}";

    public static string Disease(MasterDisease d) => $"{d.Code}　{d.Name}　傷病名コード {d.ClaimCode}{Unavailable(d.Available)}";

    public static string Modifier(MasterModifier m) => $"{m.Code}　{m.Name}　修飾語コード {m.ClaimCode}　{Position(m.Position)}{Unavailable(m.Available)}";

    public static string LabTest(MasterLabTest t) => $"{t.Code}　{t.Name}　請求用コード {t.ClaimCode ?? "なし"}　検体 {Specimen(t.Specimen)}{Unavailable(t.Available)}";

    // ======================= 値の書き方 =======================

    public static string Strength(MasterDrug drug) => drug.Strength is { } s ? $"{Amount(s.Amount)} {drug.LabelOf(s.Unit)}" : "なし";

    public static string Unit(MasterUnit unit) => $"{WithCode(unit.Label, unit.Code.Value)}（{(unit.Substance == DoseSubstance.Product ? "製剤量" : "成分量")}、小数{unit.Decimals}桁）";

    public static string TotalUnit(MasterTotalUnit unit) => $"{WithCode(unit.Label, unit.Code.Value)}（小数{unit.Decimals}桁）";

    /// <summary>表示名と、違うときは符号（表示名だけが同じ別の単位を見分ける）。</summary>
    public static string WithCode(string label, string code) => label == code ? label : $"{label}［{code}］";

    public static string Route(string route) => route switch { "oral" => "内服", "injection" => "注射", "external" => "外用", _ => route };

    public static string Specimen(string specimen) => specimen switch { "blood" => "血液", "urine" => "尿", "other" => "その他", _ => specimen };

    public static string Position(string position) => position switch { "prefix" => "前に付ける", "suffix" => "後ろに付ける", _ => position };

    public static string Times(short? times) => times is { } n ? n.ToString(CultureInfo.InvariantCulture) : "なし";

    public static string Duration(string kind) => kind switch { "days" => "日数", "times" => "回数", _ => kind };

    public static string Timings(IReadOnlyList<string> timings) =>
        timings.Count == 0 ? "なし" : string.Join("・", timings.Select(t => t switch { "morning" => "朝", "noon" => "昼", "evening" => "夕", "bedtime" => "寝る前", _ => t }));

    private static string Unavailable(bool available) => available ? "" : "　使えない";

    public static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>含量の数（末尾の0を書かない。DB の numeric(14,4) は 250.0000 で返る）。</summary>
    public static string Amount(decimal amount) => amount.ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>単位の表示名 → 符号。薬の行の単位と、ZERO に埋め込んだ単位を合わせる。</summary>
    public static IReadOnlyDictionary<string, string> UnitLabels(IEnumerable<MasterDrug> drugs, IReadOnlyDictionary<string, string> knownUnits)
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (code, label) in knownUnits)
        {
            labels.TryAdd(label, code);
        }

        foreach (var unit in drugs.SelectMany(d => d.Units))
        {
            labels[unit.Label] = unit.Code.Value;
        }

        return labels;
    }

    /// <summary>
    /// 薬の名前の中の数と、含量が合うか（4.3節の「拒まずに知らせるもの」。申し送りの臨床安全 R1）。名前に数があり、そのどれも含量と同じでなければ「合わない」。
    /// 数のすぐ後ろが単位の表示名なら、単位も比べる（名前が「250mg」で含量が 250 μg の薬を見つける）。名前に数のない薬・含量のない薬は対象にしない。
    /// </summary>
    public sealed partial class NameStrengthCheck(IReadOnlyDictionary<string, string> unitLabels)
    {
        /// <summary>比べる形の表示名 → 符号。長い表示名を先に当てる（「mg」を「m」と読まない）。</summary>
        private readonly (string Label, string Code)[] _labels =
            [.. unitLabels.Select(u => (Label: Normalize(u.Key), Code: u.Value)).Where(u => u.Label is { Length: > 0 }).Select(u => (u.Label!, u.Code)).OrderByDescending(u => u.Item1.Length)];

        public bool IsMismatched(MasterDrug drug)
        {
            if (drug.Strength is not { } strength || Normalize(drug.Name) is not { } name)
            {
                return false;
            }

            var found = false;
            var unitLabel = Normalize(drug.LabelOf(strength.Unit));
            foreach (Match number in NumberPattern().Matches(name))
            {
                if (!decimal.TryParse(number.Value.Replace(",", "", StringComparison.Ordinal), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
                {
                    continue;
                }

                found = true;
                if (value == strength.Amount && UnitAfter(name, number.Index + number.Length) is var (label, code) && (code is null || code == strength.Unit.Value || label == unitLabel))
                {
                    return false;
                }
            }

            return found;
        }

        /// <summary>数のすぐ後ろ（空白は飛ばす）の単位。英字の単位の後に英字が続くときは、単位とみなさない（「g」と「gel」）。</summary>
        private (string? Label, string? Code) UnitAfter(string name, int start)
        {
            while (start < name.Length && char.IsWhiteSpace(name[start]))
            {
                start++;
            }

            foreach (var (label, code) in _labels)
            {
                var end = start + label.Length;
                if (string.CompareOrdinal(name, start, label, 0, label.Length) == 0
                    && !(end < name.Length && char.IsAsciiLetter(label[^1]) && char.IsAsciiLetter(name[end])))
                {
                    return (label, code);
                }
            }

            return (null, null);
        }

        private static string? Normalize(string text)
        {
            try
            {
                return text.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
            }
            catch (ArgumentException)
            {
                return null; // 正規化できない文字を含む古い行
            }
        }

        [GeneratedRegex(@"(?:[0-9]{1,3}(?:,[0-9]{3})+|[0-9]+)(?:\.[0-9]+)?", RegexOptions.CultureInvariant)]
        private static partial Regex NumberPattern();
    }
}
