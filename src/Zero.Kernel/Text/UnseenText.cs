using System.Globalization;
using System.Text;

namespace Zero.Kernel.Text;

/// <summary>
/// 画面に出ない文字の見分け（docs/specs/order-master-loading.md 4.3節の (b)、#1668）。Records（測定の項目・ひな形の名前）・Reception（診療科の名前）・Orders（マスタのファイル）の
/// 検査が共通に使う部分だけを置く。U+FFFD・未割り当て・私用領域・空白の扱いは呼ぶ側ごとに違うので、ここに入れない（入れると、ほかの呼ぶ側の振る舞いが変わる）。
/// </summary>
public static class UnseenText
{
    /// <summary>制御文字（Cc）・見えない／向きを変える書式の文字（Cf）・行と段落の区切り（Zl・Zp）。</summary>
    public static bool IsControlOrFormat(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    /// <summary>分類は書式の文字（Cf）でないが、画面に出ない文字：異体字セレクタ、結合の印、ハングルの埋め草、点字の空白。</summary>
    public static bool IsUnseenMark(Rune rune) => rune.Value is
        (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF) or (>= 0x180B and <= 0x180D) or 0x180F
        or 0x034F or 0x115F or 0x1160 or 0x3164 or 0xFFA0 or 0x2800;
}
