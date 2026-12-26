using System.Globalization;
using System.Text;

namespace Zero.Modules.Records;

/// <summary>記録のモジュールの1行の文字（名前・見出し）に入れさせない文字。ひな形の名前と測定の項目の名前が同じ決まりを使う。</summary>
internal static class RecordText
{
    /// <summary>制御文字（Cc）・見えない／向きを変える書式の文字（Cf）・行と段落の区切り（Zl・Zp）。</summary>
    public static bool IsForbidden(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
}

/// <summary>
/// 測定の項目の名前の決まり（docs/specs/preinterview.md 17.3・17.4、ADR-0066、#1244）。名前は作った後に変えられないので、作るときと「使う」に戻すときに確かめる。
/// </summary>
internal static class MeasurementItemNames
{
    public const int MaxLength = 40;

    /// <summary>新しい項目の名前として使えるか（前後の空白は削ってから渡す）。見た目が空になる名前も断る。</summary>
    public static bool IsValidNew(string name) =>
        name.Length is >= 1 and <= MaxLength && !name.EnumerateRunes().Any(RecordText.IsForbidden) && LookKey(name).Length > 0;

    /// <summary>
    /// 同じに見える名前を見つけるための形：NFKC にそろえ、空白と見えない文字を除き、大文字・小文字を区別しない。比べるためだけに使い、保存も表示もしない。
    /// 除いてからもう一度そろえるのは、間に見えない文字があると濁点などが組にならないため。
    /// </summary>
    public static string LookKey(string name) =>
        Visible(Visible(name).Normalize(NormalizationForm.FormKC)).ToUpperInvariant().Normalize(NormalizationForm.FormKC);

    /// <summary>その名前が、標準の7つの名前のどれかと同じに見えるか（その標準の項目がなくても、使っていなくても）。</summary>
    public static bool LooksLikeStandard(string name)
    {
        var key = LookKey(name);
        return Enum.GetValues<StandardMeasurementKind>().Any(k => LookKey(MeasurementCodes.Standard(k).Name) == key);
    }

    /// <summary>
    /// 「使う」に戻すときに名前を照らす項目か。医療機関の項目はいつも照らす。標準の項目は種類の重なりで守られているので照らさないが、
    /// #1244 の前に標準と違う名前にしたものは、ほかの欄と同じ名前で並びうるので照らす。
    /// </summary>
    public static bool NeedsNameCheck(MeasurementItemRow item) =>
        !MeasurementCodes.TryParseKind(item.StandardKind, out var kind) || LookKey(item.Name) != LookKey(MeasurementCodes.Standard(kind).Name);

    private static string Visible(string text)
    {
        var kept = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (!Rune.IsWhiteSpace(rune) && !RecordText.IsForbidden(rune) && !IsUnseenMark(rune))
            {
                kept.Append(rune.ToString());
            }
        }

        return kept.ToString();
    }

    /// <summary>分類は書式の文字（Cf）でないが、画面に出ない文字：異体字セレクタ、結合の印、ハングルの埋め草、点字の空白。</summary>
    private static bool IsUnseenMark(Rune rune) => rune.Value is
        (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF) or (>= 0x180B and <= 0x180D) or 0x180F
        or 0x034F or 0x115F or 0x1160 or 0x3164 or 0xFFA0 or 0x2800;
}
