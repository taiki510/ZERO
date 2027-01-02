using System.Text;

namespace Zero.Kernel.Identifiers;

/// <summary>
/// 職員が打った番号の文字を、読む前にそろえる（患者番号と検査の依頼番号。docs/specs/specimen-collection.md 3.1）：全角を半角に直し（NFKC）、空白とハイフンを除く。
/// 正規化の関数は U+FFFE と対でないサロゲートで例外を投げるので、それを含む文字は正規化する前に「読めない」とする（#1279）。
/// </summary>
public static class TypedNumberText
{
    /// <summary>そろえた文字。null と、正規化できない文字を含むものは false。</summary>
    public static bool TryNormalize(string? text, out string normalized)
    {
        normalized = string.Empty;
        if (text is null || !CanNormalize(text))
        {
            return false;
        }

        var result = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormKC))
        {
            if (c is not (' ' or '-' or '　'))
            {
                result.Append(c);
            }
        }

        normalized = result.ToString();
        return true;
    }

    private static bool CanNormalize(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\uFFFE')
            {
                return false;
            }

            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(text[i]))
            {
                return false;
            }
        }

        return true;
    }
}
