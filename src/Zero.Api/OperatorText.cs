using System.Globalization;
using System.Text;

namespace Zero.Api;

/// <summary>
/// 運用者のコマンドが端末に出す文字の共通の決まり（docs/specs/staff-administration.md 12・21.5節）。
/// </summary>
internal static class OperatorText
{
    /// <summary>
    /// DB から読んだ氏名・理由などを、端末に出してよい形にする。制御文字（ESC・改行など）・書式の文字（向きを変えるものなど）・行と段落の区切り・
    /// 対にならないサロゲートは、そのまま出さず <c>\u{1B}</c> のように書く。氏名と理由は、乗っ取った管理者が決められる：そのまま出すと、
    /// 表示を消す・にせの行を足すことで、「頼んできた人が直前に止めた」ことを隠せる。
    /// </summary>
    public static string Safe(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var safe = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var paired = char.IsSurrogatePair(text, i);
            var category = paired ? CharUnicodeInfo.GetUnicodeCategory(text, i) : char.GetUnicodeCategory(text[i]);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)
            {
                var value = paired ? char.ConvertToUtf32(text, i) : text[i];
                safe.Append(CultureInfo.InvariantCulture, $"\\u{{{value:X}}}");
            }
            else
            {
                safe.Append(text, i, paired ? 2 : 1);
            }

            if (paired)
            {
                i++;
            }
        }

        return safe.ToString();
    }

    /// <summary>日時（協定世界時、秒まで）。</summary>
    public static string Time(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
