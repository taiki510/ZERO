using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Zero.Kernel.Text;

namespace Zero.Modules.Orders;

/// <summary>ファイルの中の1つの版（種類・出典・版・公開日・要約値）。</summary>
internal sealed record OrderMasterFileRelease(string Kind, string Source, string Version, DateOnly PublishedOn, string ContentSha256);

/// <summary>断る所。場所（ファイル全体の誤りは空）と符号だけを持つ：ファイルの中の文字（値・項目の名前）は持たない（5.1節）。</summary>
internal readonly record struct OrderMasterProblem(string Place, string Code);

/// <summary>断る所の集まり。先頭の20件と、全部の数を持つ。</summary>
internal sealed class OrderMasterProblems
{
    public const int Listed = 20;

    private readonly List<OrderMasterProblem> _first = [];

    public IReadOnlyList<OrderMasterProblem> First => _first;

    public int Count { get; private set; }

    public void Add(string place, string code)
    {
        Count++;
        if (_first.Count < Listed)
        {
            _first.Add(new OrderMasterProblem(place, code));
        }
    }
}

/// <summary>
/// 読んだ結果。<see cref="Form"/>（(a) 形の検証）に1つでもあれば <see cref="Releases"/> と <see cref="Content"/> は空。
/// <see cref="ContentProblems"/>（(b) 中身の検証）だけに合わないファイルは、版と要約値を持つ（前に受け付けた原本の照らしに使う。5.1節）。
/// </summary>
internal sealed record OrderMasterFile(OrderMasterProblems Form, OrderMasterProblems ContentProblems, IReadOnlyList<OrderMasterFileRelease> Releases, MasterContent Content);

/// <summary>
/// 外から読み込むマスタのファイルを読む（docs/specs/order-master-loading.md 4節・5.1節、ADR-0071、#1668）。バイト列と、照らす単位の表を受け取って結果を返すだけにする：
/// DB・ファイル・時計・ネットワーク・埋め込みの目録に触らない（構造の試験で守る）。値は直して受けず、拒む。
/// <list type="bullet">
/// <item>(a) 形の検証：安全に読めて DB に入ること。<b>後の版で厳しくしない</b>（前に受け付けた原本が引っ越せなくなる。4.4節、HZ-310）。埋め込みの中身と照らす決まりを置かない。</item>
/// <item>(b) 中身の検証：量・単位・名前の誤り。後から足してよい。</item>
/// </list>
/// 要約値と行は、どちらもこの1回で渡されたバイト列から作る（見せた中身と、書く中身が同じになる）。
/// </summary>
internal static partial class OrderMasterFileReader
{
    private const int MaxItems = 50_000;
    private const int MaxUnits = 20;
    private const int MaxDepth = 8;
    private const decimal MaxStrength = 100_000_000m;

    private const string NotUtf8 = "master.not_utf8";
    private const string NotJson = "master.not_json";
    private const string WrongType = "master.wrong_type";
    private const string UnknownItem = "master.unknown_item";
    private const string DuplicateItem = "master.duplicate_item";
    private const string MissingItem = "master.missing_item";
    private const string WrongGroup = "master.wrong_group";
    private const string OutOfRange = "master.out_of_range";
    private const string SourceReserved = "master.source_reserved";
    private const string SourceNotComparable = "master.source_not_comparable";
    private const string InvalidText = "master.invalid_text";
    private const string InvalidLength = "master.invalid_length";
    private const string InvalidCode = "master.invalid_code";
    private const string DuplicateCode = "master.duplicate_code";
    private const string InvalidDate = "master.invalid_date";
    private const string InvalidValue = "master.invalid_value";
    private const string InvalidAmount = "master.invalid_amount";
    private const string InvalidClaimCode = "master.invalid_claim_code";
    private const string TimesMismatch = "master.times_mismatch";

    private const string UnseenCharacter = "master.unseen_character";
    private const string SurroundingSpace = "master.surrounding_space";
    private const string ProductUnitMissing = "master.product_unit_missing";
    private const string IngredientWithoutStrength = "master.ingredient_without_strength";
    private const string IngredientUnitMismatch = "master.ingredient_unit_mismatch";
    private const string UnitLabelConflict = "master.unit_label_conflict";
    private const string UnitLabelConflictEmbedded = "master.unit_label_conflict_with_zero";
    private const string StrengthDecimals = "master.strength_decimals";
    private const string TotalUnitsMissing = "master-total-units-missing";
    private const string TotalUnitsOnOral = "master.total_units_on_oral";
    private const string DuplicateTiming = "master.duplicate_timing";

    /// <summary>
    /// ファイルを読む。<paramref name="knownUnits"/> は、ZERO に埋め込んだマスタの単位（符号 → 表示名）。(b) だけが使う。
    /// </summary>
    public static OrderMasterFile Read(ReadOnlyMemory<byte> file, IReadOnlyDictionary<string, string> knownUnits)
    {
        var form = new OrderMasterProblems();
        var content = new OrderMasterProblems();
        var bytes = file.Span.StartsWith("\uFEFF"u8) ? file[3..] : file; // 先頭の BOM は許す
        var text = Decode(bytes.Span, form);
        if (text is null)
        {
            return new OrderMasterFile(form, content, [], MasterContent.Empty);
        }

        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false, MaxDepth = MaxDepth });
            new FormCheck(form).Root(document.RootElement);
        }
        catch (JsonException)
        {
            form.Add("", NotJson); // 例外の文は出さない（項目の名前を含む）
        }

        if (form.Count > 0)
        {
            return new OrderMasterFile(form, content, [], MasterContent.Empty);
        }

        // 形が通った後の読み方は、種まき・取り込みと同じ1つの関数（OrderMasterItems.FromJson）。
        var releases = new List<OrderMasterFileRelease>();
        var items = MasterContent.Empty;
        foreach (var (kind, source, version, publishedOn, sha, node) in OrdersModule.MasterReleasesOf(text))
        {
            releases.Add(new OrderMasterFileRelease(kind, source, version, publishedOn, sha));
            var part = OrderMasterItems.FromJson(kind, node);
            items = new MasterContent(
                [.. items.Drugs, .. part.Drugs], [.. items.Usages, .. part.Usages], [.. items.Diseases, .. part.Diseases],
                [.. items.Modifiers, .. part.Modifiers], [.. items.LabTests, .. part.LabTests]);
        }

        new ContentCheck(content, knownUnits).All(releases[0].Source, releases[0].Version, items);
        return new OrderMasterFile(form, content, releases, items);
    }

    private static string? Decode(ReadOnlySpan<byte> bytes, OrderMasterProblems problems)
    {
        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            problems.Add("", NotUtf8);
            return null;
        }
    }

    /// <summary>「比べる形」（preinterview.md 17.4節の測定の項目の名前と同じ）。比べるためだけに使い、保存も表示もしない。正規化できない文字を含めば null。</summary>
    internal static string? LookKey(string text)
    {
        if (text.EnumerateRunes().Any(IsNoncharacter))
        {
            return null;
        }

        try
        {
            return Visible(Visible(text).Normalize(NormalizationForm.FormKC)).ToUpperInvariant().Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string Visible(string text)
    {
        var kept = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (!Rune.IsWhiteSpace(rune) && !UnseenText.IsControlOrFormat(rune) && !UnseenText.IsUnseenMark(rune))
            {
                kept.Append(rune.ToString());
            }
        }

        return kept.ToString();
    }

    /// <summary>文字として使わないと決まっている符号（U+FFFE など）。正規化が例外になる。</summary>
    private static bool IsNoncharacter(Rune rune) => (rune.Value & 0xFFFE) == 0xFFFE || rune.Value is >= 0xFDD0 and <= 0xFDEF;

    /// <summary>(a) 形の検証。<b>厳しくしない</b>（4.4節）。</summary>
    private sealed partial class FormCheck(OrderMasterProblems problems)
    {
        private static readonly string[] Groups = ["drugs", "usages", "diseases", "modifiers", "labTests"];

        public void Root(JsonElement root)
        {
            var items = Object(root, "", ["source", "version", "publishedOn"], ["comment", .. Groups]);
            if (items is null)
            {
                return;
            }

            if (items.TryGetValue("source", out var source) && Text(source, "source", 1, 100) is { } sourceText)
            {
                CheckSource(sourceText);
            }

            if (items.TryGetValue("version", out var version))
            {
                Text(version, "version", 1, 50);
            }

            if (items.TryGetValue("publishedOn", out var publishedOn) && Text(publishedOn, "publishedOn", 0, int.MaxValue) is { } date
                && !(DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day.Year is >= 1900 and <= 2100))
            {
                problems.Add("publishedOn", InvalidDate);
            }

            if (items.TryGetValue("comment", out var comment))
            {
                Text(comment, "comment", 0, int.MaxValue);
            }

            var drugGroup = items.ContainsKey("drugs") || items.ContainsKey("usages");
            var diseaseGroup = items.ContainsKey("diseases") || items.ContainsKey("modifiers");
            var labGroup = items.ContainsKey("labTests");
            if ((drugGroup ? 1 : 0) + (diseaseGroup ? 1 : 0) + (labGroup ? 1 : 0) != 1
                || items.ContainsKey("diseases") != items.ContainsKey("modifiers")) // 病名と修飾語は両方を書く（修飾語は空の並びでもよい）
            {
                problems.Add("", WrongGroup);
            }

            List(items, "drugs", 1, MaxItems, Drug);
            List(items, "usages", 1, MaxItems, Usage);
            List(items, "diseases", 1, MaxItems, Disease);
            List(items, "modifiers", 0, MaxItems, Modifier);
            List(items, "labTests", 1, MaxItems, LabTest);
        }

        /// <summary>
        /// 出典の予約：「比べる形」で ZERO で始まるものを拒む（埋め込みのマスタの出典は必ず ZERO で始める）。比べる形にできない出典も拒む。
        /// 今の埋め込みの一覧とは照らさない（一覧が増えると、前に受け付けた原本が通らなくなる）。
        /// </summary>
        private void CheckSource(string source)
        {
            var key = LookKey(source);
            if (key is null)
            {
                problems.Add("source", SourceNotComparable);
            }
            else if (key.StartsWith("ZERO", StringComparison.Ordinal))
            {
                problems.Add("source", SourceReserved);
            }
        }

        private void Drug(JsonElement item, string place, HashSet<string> codes)
        {
            if (Object(item, place, ["code", "name", "nameKana", "productUnit", "strength", "route", "available", "units"], ["claimCode", "totalUnits"]) is not { } d)
            {
                return;
            }

            Code(d, place, codes);
            Names(d, place, 200);
            UnitCode(d, "productUnit", place);
            OneOf(d, "route", place, "oral", "injection", "external");
            Bool(d, "available", place);
            ClaimCode(d, place, 9);
            Strength(d, place);
            List(d, "units", 1, MaxUnits, (u, p, seen) => Unit(u, p, seen, total: false), place);
            List(d, "totalUnits", 0, MaxUnits, (u, p, seen) => Unit(u, p, seen, total: true), place);
        }

        private void Strength(Dictionary<string, JsonElement> drug, string place)
        {
            if (!drug.TryGetValue("strength", out var strength) || strength.ValueKind == JsonValueKind.Null)
            {
                return;
            }

            var at = $"{place}.strength";
            if (Object(strength, at, ["amount", "unit"], []) is not { } s)
            {
                return;
            }

            if (s.TryGetValue("amount", out var amount) && Text(amount, $"{at}.amount", 0, int.MaxValue) is { } text
                && !(AmountPattern().IsMatch(text) && decimal.Parse(text, CultureInfo.InvariantCulture) is > 0 and <= MaxStrength))
            {
                problems.Add($"{at}.amount", InvalidAmount);
            }

            UnitCode(s, "unit", at);
        }

        private void Unit(JsonElement item, string place, HashSet<string> codes, bool total)
        {
            string[] required = total ? ["code", "label", "decimals"] : ["code", "label", "substance", "decimals"];
            if (Object(item, place, required, []) is not { } u)
            {
                return;
            }

            Code(u, place, codes);
            if (u.TryGetValue("label", out var label))
            {
                Text(label, $"{place}.label", 1, 20);
            }

            if (!total)
            {
                OneOf(u, "substance", place, "product", "ingredient");
            }

            Integer(u, "decimals", place, 0, 3);
        }

        private void Usage(JsonElement item, string place, HashSet<string> codes)
        {
            if (Object(item, place, ["code", "name", "timings", "timesPerDay", "durationKind", "available"], []) is not { } u)
            {
                return;
            }

            Code(u, place, codes);
            Names(u, place, 100);
            OneOf(u, "durationKind", place, "days", "times");
            Bool(u, "available", place);

            // DB の CHECK（ck_usage_timings・ck_usage_times_per_day・ck_usage_timings_count）と同じ決まり。
            var timings = 0;
            List(u, "timings", 0, 24, (t, p, _) =>
            {
                timings++;
                if (Text(t, p, 0, int.MaxValue) is { } timing && timing is not ("morning" or "noon" or "evening" or "bedtime"))
                {
                    problems.Add(p, InvalidValue);
                }
            }, place);
            var times = u.TryGetValue("timesPerDay", out var value) && value.ValueKind != JsonValueKind.Null ? Integer(u, "timesPerDay", place, 1, 24) : null;
            if (timings > 0 && u.ContainsKey("timesPerDay") && (value.ValueKind == JsonValueKind.Null || (times is { } n && n != timings)))
            {
                problems.Add($"{place}.timesPerDay", TimesMismatch);
            }
        }

        private void Disease(JsonElement item, string place, HashSet<string> codes)
        {
            if (Object(item, place, ["code", "claimCode", "name", "nameKana", "available"], []) is not { } d)
            {
                return;
            }

            Code(d, place, codes);
            Names(d, place, 200);
            ClaimCode(d, place, 7);
            Bool(d, "available", place);
        }

        private void Modifier(JsonElement item, string place, HashSet<string> codes)
        {
            if (Object(item, place, ["code", "claimCode", "name", "nameKana", "position", "available"], []) is not { } m)
            {
                return;
            }

            Code(m, place, codes);
            Names(m, place, 50);
            ClaimCode(m, place, 4);
            OneOf(m, "position", place, "prefix", "suffix");
            Bool(m, "available", place);
        }

        private void LabTest(JsonElement item, string place, HashSet<string> codes)
        {
            if (Object(item, place, ["code", "name", "nameKana", "specimen", "available"], ["claimCode"]) is not { } t)
            {
                return;
            }

            Code(t, place, codes, LabTestCodePattern());
            Names(t, place, 100);
            ClaimCode(t, place, 9);
            OneOf(t, "specimen", place, "blood", "urine", "other");
            Bool(t, "available", place);
        }

        // ---- 項目ごと ----

        /// <summary>
        /// 項目の過不足と重なりを見て、知っている項目だけを返す。知らない項目・重なった項目の名前は出さず、親の場所だけを出す
        /// （誤って患者の一覧を渡したとき、項目の名前が氏名や患者番号のことがある。5.1節）。
        /// </summary>
        private Dictionary<string, JsonElement>? Object(JsonElement element, string place, string[] required, string[] optional)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                problems.Add(place, WrongType);
                return null;
            }

            var found = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            var (unknown, duplicate) = (false, false);
            foreach (var property in element.EnumerateObject())
            {
                var name = Array.Find(required, property.NameEquals) ?? Array.Find(optional, property.NameEquals);
                if (name is null)
                {
                    unknown = true;
                }
                else if (!found.TryAdd(name, property.Value))
                {
                    duplicate = true;
                }
            }

            if (unknown)
            {
                problems.Add(place, UnknownItem);
            }

            if (duplicate)
            {
                problems.Add(place, DuplicateItem);
            }

            foreach (var name in required)
            {
                if (!found.ContainsKey(name))
                {
                    problems.Add(Under(place, name), MissingItem); // ここの名前は決まりの側の名前で、ファイルの文字ではない
                }
            }

            return found;
        }

        private void List(Dictionary<string, JsonElement> parent, string name, int min, int max, Action<JsonElement, string, HashSet<string>> each, string parentPlace = "")
        {
            if (!parent.TryGetValue(name, out var list))
            {
                return;
            }

            var place = Under(parentPlace, name);
            if (list.ValueKind != JsonValueKind.Array)
            {
                problems.Add(place, WrongType);
                return;
            }

            var count = list.GetArrayLength();
            if (count < min || count > max)
            {
                problems.Add(place, OutOfRange);
                return; // 上限を超えた並びの中は見ない
            }

            var codes = new HashSet<string>(StringComparer.Ordinal);
            var index = 0;
            foreach (var item in list.EnumerateArray())
            {
                each(item, $"{place}[{index++}]", codes);
            }
        }

        private void Code(Dictionary<string, JsonElement> item, string place, HashSet<string> codes, Regex? pattern = null)
        {
            if (!item.TryGetValue("code", out var element) || Text(element, $"{place}.code", 0, int.MaxValue) is not { } code)
            {
                return;
            }

            if (!(pattern ?? CodePattern()).IsMatch(code))
            {
                problems.Add($"{place}.code", InvalidCode);
            }
            else if (!codes.Add(code))
            {
                problems.Add($"{place}.code", DuplicateCode);
            }
        }

        private void UnitCode(Dictionary<string, JsonElement> item, string name, string place)
        {
            if (item.TryGetValue(name, out var element) && Text(element, $"{place}.{name}", 0, int.MaxValue) is { } code && !CodePattern().IsMatch(code))
            {
                problems.Add($"{place}.{name}", InvalidCode);
            }
        }

        /// <summary>名前と、あればカナ（空は許す。検索に出ないだけ）。</summary>
        private void Names(Dictionary<string, JsonElement> item, string place, int maxName)
        {
            if (item.TryGetValue("name", out var name))
            {
                Text(name, $"{place}.name", 1, maxName);
            }

            if (item.TryGetValue("nameKana", out var kana))
            {
                Text(kana, $"{place}.nameKana", 0, 200);
            }
        }

        private void ClaimCode(Dictionary<string, JsonElement> item, string place, int digits)
        {
            if (item.TryGetValue("claimCode", out var element) && Text(element, $"{place}.claimCode", 0, int.MaxValue) is { } code
                && !(code.Length == digits && code.All(char.IsAsciiDigit) && !(digits == 7 && code == DiseaseClaimCode.Uncoded.Value)))
            {
                problems.Add($"{place}.claimCode", InvalidClaimCode);
            }
        }

        private void OneOf(Dictionary<string, JsonElement> item, string name, string place, params string[] allowed)
        {
            if (item.TryGetValue(name, out var element) && Text(element, $"{place}.{name}", 0, int.MaxValue) is { } value && !allowed.Contains(value, StringComparer.Ordinal))
            {
                problems.Add($"{place}.{name}", InvalidValue);
            }
        }

        private void Bool(Dictionary<string, JsonElement> item, string name, string place)
        {
            if (item.TryGetValue(name, out var element) && element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                problems.Add($"{place}.{name}", WrongType);
            }
        }

        private int? Integer(Dictionary<string, JsonElement> item, string name, string place, int min, int max)
        {
            if (!item.TryGetValue(name, out var element))
            {
                return null;
            }

            if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var value))
            {
                problems.Add($"{place}.{name}", WrongType);
                return null;
            }

            if (value < min || value > max)
            {
                problems.Add($"{place}.{name}", OutOfRange);
                return null;
            }

            return value;
        }

        /// <summary>文字列の共通の決まり：U+0000 と、対になっていないサロゲートを拒む（DB に入らない）。長さは DB と同じ数え方（Unicode の文字の数）。</summary>
        private string? Text(JsonElement element, string place, int min, int max)
        {
            if (element.ValueKind != JsonValueKind.String)
            {
                problems.Add(place, WrongType);
                return null;
            }

            string text;
            try
            {
                text = element.GetString()!;
            }
            catch (InvalidOperationException) // 対になっていないサロゲートの書き方（\ud842 だけ、など）
            {
                problems.Add(place, InvalidText);
                return null;
            }

            if (text.Contains('\0', StringComparison.Ordinal))
            {
                problems.Add(place, InvalidText);
                return null;
            }

            var length = text.EnumerateRunes().Count();
            if (length < min || length > max)
            {
                problems.Add(place, InvalidLength);
                return null;
            }

            return text;
        }

        private static string Under(string place, string name) => place.Length == 0 ? name : $"{place}.{name}";
    }

    [GeneratedRegex(@"^[A-Za-z0-9_]{1,32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    [GeneratedRegex(@"^ZL[0-9]{4}\z", RegexOptions.CultureInvariant)]
    private static partial Regex LabTestCodePattern();

    /// <summary>10進の含量。指数・符号・桁の区切り・余分な先頭の0を受けない。</summary>
    [GeneratedRegex(@"^(0|[1-9][0-9]{0,8})(\.[0-9]{1,4})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex AmountPattern();

    /// <summary>(b) 中身の検証（4.3節）。後から足してよい。</summary>
    private sealed class ContentCheck(OrderMasterProblems problems, IReadOnlyDictionary<string, string> knownUnits)
    {
        /// <summary>単位の符号 → 表示名の比べる形。</summary>
        private readonly Dictionary<string, (string Label, bool Embedded)> _labelOf = new(StringComparer.Ordinal);

        /// <summary>表示名の比べる形 → 単位の符号。</summary>
        private readonly Dictionary<string, (string Code, bool Embedded)> _codeOf = new(StringComparer.Ordinal);

        public void All(string source, string version, MasterContent content)
        {
            foreach (var (code, label) in knownUnits)
            {
                if (LookKey(label) is { } key)
                {
                    _labelOf[code] = (key, true);
                    _codeOf.TryAdd(key, (code, true));
                }
            }

            Characters(source, "source");
            Characters(version, "version");
            Each(content.Drugs, "drugs", Drug);
            Each(content.Usages, "usages", (u, place) =>
            {
                Characters(u.Name, $"{place}.name");
                if (u.Timings.Distinct(StringComparer.Ordinal).Count() != u.Timings.Count)
                {
                    problems.Add($"{place}.timings", DuplicateTiming);
                }
            });
            Each(content.Diseases, "diseases", (d, place) => Names(d.Name, d.NameKana, place));
            Each(content.Modifiers, "modifiers", (m, place) => Names(m.Name, m.NameKana, place));
            Each(content.LabTests, "labTests", (t, place) => Names(t.Name, t.NameKana, place));
        }

        private static void Each<T>(IReadOnlyList<T> items, string group, Action<T, string> check)
        {
            for (var i = 0; i < items.Count; i++)
            {
                check(items[i], $"{group}[{i}]");
            }
        }

        private void Drug(MasterDrug drug, string place)
        {
            Names(drug.Name, drug.NameKana, place);

            // 1：製剤の単位が、製剤量の単位としてある
            if (!drug.Units.Any(u => u.Code == drug.ProductUnit && u.Substance == DoseSubstance.Product))
            {
                problems.Add($"{place}.productUnit", ProductUnitMissing);
            }

            for (var i = 0; i < drug.Units.Count; i++)
            {
                var (unit, at) = (drug.Units[i], $"{place}.units[{i}]");
                UnitLabel(unit.Code.Value, unit.Label, $"{at}.label");
                if (unit.Substance != DoseSubstance.Ingredient)
                {
                    continue;
                }

                // 2：成分量の単位は、含量の単位と同じ（違うと、換算できないか別の単位で読まれる）
                if (drug.Strength is not { } strength)
                {
                    problems.Add($"{at}.substance", IngredientWithoutStrength);
                }
                else if (strength.Unit != unit.Code)
                {
                    problems.Add($"{at}.code", IngredientUnitMismatch);
                }
                else if (Decimals(strength.Amount) > unit.Decimals)
                {
                    // 5：含量の小数の桁（末尾の0を除く）が、成分量の単位で入れられる桁を超えない
                    problems.Add($"{at}.decimals", StrengthDecimals);
                }
            }

            for (var i = 0; i < drug.TotalUnits.Count; i++)
            {
                UnitLabel(drug.TotalUnits[i].Code.Value, drug.TotalUnits[i].Label, $"{place}.totalUnits[{i}].label");
            }

            // 6：投与総量の単位は、注射・外用に1つ以上。内服には書かない
            if (TotalQuantityRules.IsRequired(drug.Route) && drug.TotalUnits.Count == 0)
            {
                problems.Add($"{place}.totalUnits", TotalUnitsMissing);
            }
            else if (!TotalQuantityRules.IsRequired(drug.Route) && drug.TotalUnits.Count > 0)
            {
                problems.Add($"{place}.totalUnits", TotalUnitsOnOral);
            }
        }

        /// <summary>
        /// 3・4：単位の符号と表示名が、ファイルの中（units と totalUnits を通して）と、埋め込みの単位との間で1対1。
        /// 違う符号で同じ表示（符号 ug の表示が「mg」）は、読む量が1000倍ずれる。
        /// </summary>
        private void UnitLabel(string code, string label, string place)
        {
            if (!Characters(label, place) || LookKey(label) is not { } key)
            {
                return; // 比べられない文字は、文字の検証で断っている
            }

            if (_labelOf.TryGetValue(code, out var known))
            {
                if (known.Label != key)
                {
                    problems.Add(place, known.Embedded ? UnitLabelConflictEmbedded : UnitLabelConflict);
                    return;
                }
            }
            else
            {
                _labelOf[code] = (key, false);
            }

            if (_codeOf.TryGetValue(key, out var owner))
            {
                if (owner.Code != code)
                {
                    problems.Add(place, owner.Embedded ? UnitLabelConflictEmbedded : UnitLabelConflict);
                }
            }
            else
            {
                _codeOf[key] = (code, false);
            }
        }

        private void Names(string name, string kana, string place)
        {
            Characters(name, $"{place}.name");
            Characters(kana, $"{place}.nameKana");
        }

        /// <summary>画面に出ない文字・文字化けの跡・前後の空白。1つでもあれば断る（最初の1つだけを出す）。</summary>
        private bool Characters(string text, string place)
        {
            if (text.EnumerateRunes().Any(IsRefused))
            {
                problems.Add(place, UnseenCharacter);
                return false;
            }

            if (text.Length > 0 && (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1])))
            {
                problems.Add(place, SurroundingSpace);
                return false;
            }

            return true;
        }

        private static bool IsRefused(Rune rune) =>
            rune == Rune.ReplacementChar || UnseenText.IsControlOrFormat(rune) || UnseenText.IsUnseenMark(rune)
            || Rune.GetUnicodeCategory(rune) is UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned;

        /// <summary>小数の桁の数（末尾の0を除く）。</summary>
        private static int Decimals(decimal amount)
        {
            var digits = 0;
            while (amount != decimal.Truncate(amount))
            {
                amount *= 10;
                digits++;
            }

            return digits;
        }
    }
}
