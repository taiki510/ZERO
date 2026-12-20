using System.Globalization;
using System.Text;

namespace Zero.Modules.Orders;

/// <summary>
/// 検査の API が受ける名前・理由の文字の検査（docs/specs/tenant-export.md 20.5 の (V)）。API の入口と、医療機関の書き出しの取り込みが同じ関数を呼ぶ
/// （取り込みを入口より厳しくしない：入口が通した値を取り込みで拒むと、正しい書き出しを拒んで引っ越し・復元が止まる。16.4 の correctionReason と同じ理由）。
/// </summary>
internal static class LabTextRules
{
    /// <summary>理由の長さの上限（指示の取消・結び付け・結び付けの取消。DB の CHECK と同じ）。</summary>
    public const int MaxReasonLength = 500;

    /// <summary>検査のセットの名前（前後の空白を除いて保存した値）：前後の空白がない1〜50文字、制御文字なし（LabOrdersEndpoints のセットの保存）。</summary>
    public static bool IsValidSetName(string name) =>
        name.Length is >= 1 and <= 50 && name == name.Trim() && !name.Any(char.IsControl);

    /// <summary>
    /// 見えない・向きを変える文字（一般カテゴリ Cf）と行・段落の区切り（Zl・Zp）がある（取り込みメモ 4.1 の集合のうち、改行・タブを許す自由記述に当てる分。
    /// 対応の種類の名前・指示のメモ・記録のメモ。lab-result-followups.md 5.1・5.2）。
    /// </summary>
    public static bool HasInvisibleOrBidi(string text) =>
        text.EnumerateRunes().Any(r => Rune.GetUnicodeCategory(r) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    /// <summary>検査会社の名前：空白だけでない1〜60文字、制御文字なし（LabResultsEndpoints の ReadSourceName）。</summary>
    public static bool IsValidSourceName(string name) =>
        name.Trim().Length != 0 && name.Length <= 60 && !name.Any(char.IsControl);

    /// <summary>指示の取消の理由：空白だけでない、500文字まで、改行・タブ・CR のほかの制御文字なし（LabOrdersEndpoints の取消）。</summary>
    public static bool IsValidCancellationReason(string reason) =>
        reason.Trim().Length != 0 && reason.Length <= MaxReasonLength && !HasControlOtherThanLineBreaks(reason);

    /// <summary>
    /// 結び付け・結び付けの取消の理由の形（LabResultsEndpoints の ReadReason）：500文字まで、改行・タブ・CR のほかの制御文字なし。
    /// 空白だけ（全角の空白を含む）の理由は「理由なし」として扱う（<see cref="IsBlankReason"/>）。
    /// </summary>
    public static bool IsValidReasonText(string reason) => reason.Length <= MaxReasonLength && !HasControlOtherThanLineBreaks(reason);

    /// <summary>空白だけの理由（全角の空白を含む）。API はこれを「理由なし」（null）として保存する。</summary>
    public static bool IsBlankReason(string reason) => string.IsNullOrWhiteSpace(reason.Replace('　', ' '));

    /// <summary>職員が選んだ結果のファイルの名前（1〜255文字。制御文字・見えない・向きを変える文字・行と段落の区切りを拒む。lab-results-import.md 5.2）。</summary>
    public static bool IsValidFileName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 255)
        {
            return false;
        }

        foreach (var rune in name.EnumerateRunes())
        {
            if (Rune.IsControl(rune)
                || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasControlOtherThanLineBreaks(string text) => text.Any(c => char.IsControl(c) && c is not ('\n' or '\t' or '\r'));
}
