using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Zero.Kernel.Printing;

/// <summary>
/// 紙に刷る字の幅と、行の割り方（docs/specs/prescription-slips.md 6.7、documents.md 3.3・20.11）。全角の1字を <see cref="Full"/> とし、半角の幅は紙ごとに渡す
/// （処方箋の紙は折り返して受けるので 0.5 字、文書の紙は折り返さないので、測った幅より広めに数える）。割るのはサーバーで、画面は並べるだけ。
/// </summary>
/// <param name="half">半角（ASCII の印字文字と半角カナ）の幅。全角の10分の1の単位。</param>
/// <param name="wide">半角のうち、全角と同じ幅に数える字。</param>
public sealed partial class PaperTextWidth(int half, string wide = "")
{
    /// <summary>全角の1字の幅（10分の1の単位）。</summary>
    public const int Full = 10;

    private int Of(Rune rune) =>
        rune.Value is (>= 0x20 and <= 0x7E) or (>= 0xFF61 and <= 0xFF9F) && !wide.Contains((char)rune.Value, StringComparison.Ordinal) ? half : Full;

    /// <summary>文字の並びの幅（10分の1の単位）。</summary>
    public int Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.EnumerateRunes().Sum(Of);
    }

    /// <summary>
    /// 1行 <paramref name="charsPerRow"/> 字（全角）で割る。改行では必ず割る。字を落とさず、重ねて出さない（つなぐと、改行のほかは元の文になる）。
    /// 重ねて1字に見える並び（異体字の印・濁点など）は、行に入る限り割らない。空の文は空の1行。
    /// 数値は途中で割らず、頭の「&lt;」などと後ろの単位ごと次の行へ送る（「0.5錠」が「0.」と「5錠」に分かれると、次の行だけを読んだ人が10倍の量と読む。HZ-586・HZ-598）。
    /// 1行に入らない長さのときだけ、単位、数値の順に割る。
    /// </summary>
    public IReadOnlyList<string> Wrap(string text, int charsPerRow)
    {
        ArgumentNullException.ThrowIfNull(text);
        var limit = charsPerRow * Full;
        var rows = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            var row = new StringBuilder();
            var used = 0;
            foreach (var piece in Pieces(line, limit))
            {
                var width = Of(piece);
                if (used + width > limit && row.Length > 0)
                {
                    rows.Add(row.ToString());
                    row.Clear();
                    used = 0;
                }

                row.Append(piece);
                used += width;
            }

            rows.Add(row.ToString());
        }

        return rows;
    }

    private IEnumerable<string> Pieces(string line, int limit)
    {
        var elements = new List<string>();
        for (var e = StringInfo.GetTextElementEnumerator(line); e.MoveNext();)
        {
            elements.Add(e.GetTextElement());
        }

        var shape = string.Concat(elements.Select(ShapeOf));
        for (var at = 0; at < elements.Count;)
        {
            string Joined(int length) => string.Concat(elements.Skip(at).Take(length));
            var number = Number().Match(shape, at).Length;
            var whole = new[] { Quantity().Match(shape, at).Length, number }.FirstOrDefault(n => n > 1 && Of(Joined(n)) <= limit);
            if (whole > 1)
            {
                yield return Joined(whole);
                at += whole;
                continue;
            }

            // 1行に入らない長い並びは、行をいっぱいに使って1字ずつ割る。
            foreach (var element in elements.GetRange(at, Math.Max(Math.Max(number, Letters().Match(shape, at).Length), 1)))
            {
                at++;
                if (Of(element) <= limit)
                {
                    yield return element;
                    continue;
                }

                foreach (var rune in element.EnumerateRunes())
                {
                    yield return rune.ToString();
                }
            }
        }
    }

    /// <summary>
    /// 1字の種類（割らない並びを探すための1文字）：数字（全角・漢数字・丸数字・上付きを含む）は 0、英字と単位の記号は a。全角の記号は半角に、似た記号は1つにそろえる。ほかの字はそのまま。
    /// </summary>
    private static char ShapeOf(string element)
    {
        var rune = element.EnumerateRunes().First();
        if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.DecimalDigitNumber or UnicodeCategory.OtherNumber or UnicodeCategory.LetterNumber)
        {
            return '0';
        }

        var c = rune.IsBmp ? (char)rune.Value : '\uFFFD';
        c = c is >= '！' and <= '～' ? (char)(c - '！' + '!') : c;
        return c switch
        {
            '一' or '二' or '三' or '四' or '五' or '六' or '七' or '八' or '九' or '十' or '百' or '千' or '万' or '億' => '0',
            (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or 'µ' or 'μ' or 'Ω' or '%' or '‰' or '℃' or '°' => 'a',
            '>' or '≦' or '≧' or '≤' or '≥' or '=' or '±' or '+' => '<',
            '‐' or '‑' or '–' or '−' or '⁻' => '-',
            '〜' => '~',
            '・' => '.',
            '×' => '*',
            '\u3000' or '\u00A0' => ' ',
            _ => c,
        };
    }

    private const string Unit =
        "(?:a[a0/^\\[\\].*-]{0,15}|単位|カプセル|錠|包|枚|個|本|滴|瓶|管|袋|筒|吸入|噴霧|プッシュ|グラム|ミリ|回分|日分|週間|時間|[かカヶヵケ]月|分|秒|回|日|週|月|年|歳|才|時|度|倍|割|人|歩|種類|剤)";

    /// <summary>英字の付いた数（HbA1c・B12）も1つの数と見る。</summary>
    private const string Word = "(?>a*)0[a0]*";

    /// <summary>頭の記号と、数（小数点・桁の区切り・日付・血圧の「/」・範囲でつながるものを含む）と、単位。</summary>
    [GeneratedRegex("\\G(?:[<-]{1,2} ?|[.,/~])?" + Word + "(?: ?[-/~*] ?" + Word + "|[.,:^]" + Word + ")*(?: ?/?" + Unit + "(?:/" + Unit + ")*)?")]
    private static partial Regex Quantity();

    /// <summary>単位まで入れると1行を超えるときに、それでも割らない所。</summary>
    [GeneratedRegex("\\G(?:[<-]{1,2} ?|[.,/~])?0+(?: ?[-/~*] ?0+|[.,:^]0+)*")]
    private static partial Regex Number();

    [GeneratedRegex("\\Ga+")]
    private static partial Regex Letters();
}
