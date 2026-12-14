using System.Text.RegularExpressions;

namespace Zero.Api.Tests;

/// <summary>
/// 「ログ・応答・監査ログに番号が出ていない」ことの確かめで、実行のたびに乱数で作られる ID（GUID）の一部と、探す番号が
/// たまたま一致して落ちないようにする部品（#673）。探す前に GUID を取り除く。番号を減らしたり確かめを外したりはしない：
/// ID の外に番号が出ていれば、今までどおり見つかる。
/// </summary>
public static partial class IdentifierNoise
{
    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex GuidPattern();

    /// <summary>GUID（8-4-4-4-12 の16進）を空白1つに置き換える。空白にするので、前後の文字がつながって新しい並びを作らない。</summary>
    public static string StripGuids(string text) => GuidPattern().Replace(text, " ");

    /// <summary>GUID を取り除いた text に fragment が（部分一致で）含まれるか。fragment 自身が GUID なら、取り除かずに探す。</summary>
    public static bool ContainsOutsideIds(string text, string fragment) =>
        Guid.TryParse(fragment, out _)
            ? text.Contains(fragment, StringComparison.OrdinalIgnoreCase)
            : StripGuids(text).Contains(fragment, StringComparison.Ordinal);

    /// <summary>GUID を取り除いた text に、word が単語の境（\b）で含まれるか。word 自身が GUID なら、取り除かずに（大文字小文字を区別せずに）探す。</summary>
    public static bool ContainsWordOutsideIds(string text, string word) =>
        Guid.TryParse(word, out _)
            ? Regex.IsMatch(text, $@"\b{Regex.Escape(word)}\b", RegexOptions.IgnoreCase)
            : Regex.IsMatch(StripGuids(text), $@"\b{Regex.Escape(word)}\b");

    /// <summary>GUID の外に fragment が含まれていないこと（応答の本文の確かめ用）。</summary>
    public static void AssertDoesNotContainOutsideIds(string fragment, string text, string? what = null)
    {
        if (ContainsOutsideIds(text, fragment))
            throw new Xunit.Sdk.XunitException($"{what ?? "本文"}に {fragment} が出ている");
    }
}
