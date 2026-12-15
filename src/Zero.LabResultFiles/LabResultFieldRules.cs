using System;
using System.Globalization;
using System.Text;

namespace Zero.LabResultFiles;

/// <summary>
/// 結果のファイルの欄の決まり（docs/specs/lab-results-import.md 4.1 の欄の中の文字の決まり、4.2・4.3 の欄ごとの長さ・書式）と、数の書式の確かめ・数への変換。
/// 読み取り（<see cref="LabResultFileReader"/>）と、医療機関の書き出しの取り込み（tenant-export.md 20.4・20.5 の (V)）が同じ関数を呼ぶ（決まりと変換を2つ書かない。20.3）。
/// 日付の「取り込む日以前」は取り込む日で変わるので、ここには置かない（読み取りだけが確かめる）。部品はファイルや値を読むだけで DB に触れない。
/// </summary>
public static class LabResultFieldRules
{
    /// <summary>生年月日の下限（4.3 の7）。</summary>
    public static readonly DateOnly MinBirthDate = new(1900, 1, 1);

    /// <summary>
    /// 欄の中に許さない文字がある（4.1）：制御文字（U+0000〜U+001F・U+007F〜U+009F。タブ・CR を含む）、二重引用符、
    /// 見えない・向きを変える文字（一般カテゴリ Cf）、行と段落の区切り（Zl・Zp）。コンマは欄の区切りなので、欄の値として届いた文字（書き出しの取り込み）では、これも拒む。
    /// </summary>
    public static bool HasForbiddenCharacter(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        foreach (var rune in value.EnumerateRunes())
        {
            var v = rune.Value;
            if (v < 0x20 || (v >= 0x7F && v <= 0x9F) || v == '"')
            {
                return true;
            }

            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>欄として届きうる文字（<see cref="HasForbiddenCharacter"/> に当たらず、欄の区切りのコンマを含まない）。</summary>
    public static bool IsFieldText(string value) => !HasForbiddenCharacter(value) && !value.Contains(',', StringComparison.Ordinal);

    /// <summary>文字の数（Unicode の符号位置の数。DB の char_length と同じ数え方）。</summary>
    public static int CharacterCount(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var count = 0;
        foreach (var unused in value.EnumerateRunes())
        {
            count++;
        }

        return count;
    }

    /// <summary>受付番号（4.3 の2。^[A-Za-z0-9-]{1,20}\z）。</summary>
    public static bool IsAccessionNo(string value) => IsAsciiPattern(value, 1, 20, upper: true, lower: true, digit: true, hyphen: true);

    /// <summary>送付番号（4.2 の5。^[A-Za-z0-9-]{1,32}\z）。</summary>
    public static bool IsSenderBatchId(string value) => IsAsciiPattern(value, 1, 32, upper: true, lower: true, digit: true, hyphen: true);

    /// <summary>検査会社の符号（4.2 の4。^[A-Z0-9]{2,8}\z）。</summary>
    public static bool IsSourceCode(string value) => IsAsciiPattern(value, 2, 8, upper: true, lower: false, digit: true, hyphen: false);

    /// <summary>項目の符号（4.3 の11。^[A-Za-z0-9]{1,16}\z）。</summary>
    public static bool IsItemCode(string value) => IsAsciiPattern(value, 1, 16, upper: true, lower: true, digit: true, hyphen: false);

    /// <summary>
    /// 数の書式 ^-?(0|[1-9][0-9]{0,8})(\.[0-9]{1,6})?\z（4.3 の14）を手で確かめ、通ったものだけを decimal にする。
    /// 指数・桁区切り・全角の数字・+・&lt; を許さない（正規表現の $ の教訓を避けるため、終わりまで1文字ずつ見る）。
    /// </summary>
    public static bool TryParseNumber(string value, out decimal number)
    {
        ArgumentNullException.ThrowIfNull(value);
        number = 0;
        var i = 0;
        if (i < value.Length && value[i] == '-')
        {
            i++;
        }

        var intStart = i;
        while (i < value.Length && value[i] is >= '0' and <= '9')
        {
            i++;
        }

        var intLength = i - intStart;
        if (intLength == 0 || intLength > 9 || (intLength > 1 && value[intStart] == '0'))
        {
            return false;
        }

        if (i < value.Length)
        {
            if (value[i] != '.')
            {
                return false;
            }

            i++;
            var fracStart = i;
            while (i < value.Length && value[i] is >= '0' and <= '9')
            {
                i++;
            }

            var fracLength = i - fracStart;
            if (fracLength is 0 or > 6 || i != value.Length)
            {
                return false;
            }
        }

        return decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out number);
    }

    internal static bool IsAsciiPattern(string value, int min, int max, bool upper, bool lower, bool digit, bool hyphen)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length < min || value.Length > max)
        {
            return false;
        }

        foreach (var c in value)
        {
            var ok = (upper && c is >= 'A' and <= 'Z') || (lower && c is >= 'a' and <= 'z') || (digit && c is >= '0' and <= '9') || (hyphen && c == '-');
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }
}
