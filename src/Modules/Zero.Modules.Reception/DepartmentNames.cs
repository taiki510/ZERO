using System.Globalization;
using System.Text;

namespace Zero.Modules.Reception;

/// <summary>診療科の名前の決まり（#1635）。比べ方は問診の項目の名前と同じ（見えない文字を除き、全角と半角の違いをそろえ、前後の空白を落とす）。</summary>
internal static class DepartmentNames
{
    public const int MaxLength = 40;

    /// <summary>新しい名前として使えるか（前後の空白は削ってから渡す）。制御・書式の文字、行の区切りを断り、見た目が空になる名前も断る。</summary>
    public static bool IsValid(string name) =>
        name.Length is >= 1 and <= MaxLength && !name.EnumerateRunes().Any(IsForbidden) && Key(name).Length > 0;

    /// <summary>
    /// 同じ名前かを比べる形。比べるためだけに使い、保存も表示もしない。画面に出ない文字を除いた後にそろえる（除いた後に組になる濁点があるため2回）。
    /// </summary>
    public static string Key(string name) => Visible(Visible(name).Normalize(NormalizationForm.FormKC)).Trim();

    /// <summary>
    /// 制御（Cc）・書式（Cf）・行と段落の区切り（Zl・Zp）・対でないサロゲート・割り当てのない符号（U+FFFE など。正規化が例外になる）。
    /// </summary>
    private static bool IsForbidden(Rune rune) =>
        rune == Rune.ReplacementChar
        || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator or UnicodeCategory.OtherNotAssigned;

    private static string Visible(string text)
    {
        var kept = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (!IsForbidden(rune) && !IsUnseenMark(rune))
            {
                kept.Append(rune.ToString());
            }
        }

        return kept.ToString();
    }

    /// <summary>分類は書式の文字でないが画面に出ない文字：異体字セレクタ、結合の印、ハングルの埋め草、点字の空白。</summary>
    private static bool IsUnseenMark(Rune rune) => rune.Value is
        (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF) or (>= 0x180B and <= 0x180D) or 0x180F
        or 0x034F or 0x115F or 0x1160 or 0x3164 or 0xFFA0 or 0x2800;
}
