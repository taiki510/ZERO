using System.Globalization;
using System.Text;

namespace Zero.Kernel.Printing;

/// <summary>
/// 紙に刷る字の幅と、行の割り方（docs/specs/prescription-slips.md 6.7、documents.md 3.3・20.11）。全角の1字を <see cref="Full"/> とし、半角の幅は紙ごとに渡す
/// （処方箋の紙は折り返して受けるので 0.5 字、文書の紙は折り返さないので、測った幅より広めに数える）。割るのはサーバーで、画面は並べるだけ。
/// </summary>
/// <param name="half">半角（ASCII の印字文字と半角カナ）の幅。全角の10分の1の単位。</param>
/// <param name="wide">半角のうち、全角と同じ幅に数える字。</param>
public sealed class PaperTextWidth(int half, string wide = "")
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
        var elements = StringInfo.GetTextElementEnumerator(line);
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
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
