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

    [GeneratedRegex(@"(?<=\d{2}:\d{2}:\d{2})\.\d+|(?<=\d)\.\d+(?=ms\b)")]
    private static partial Regex TimingFractionPattern();

    /// <summary>
    /// 実行のたびに変わる小数部だけを取り除く：時刻の秒より下（<c>12:00:28.3141</c> → <c>12:00:28</c>）と、経過時間（<c>8.3145ms</c> → <c>8ms</c>）。
    /// 検査値などの小数（<c>8.31</c>）を部分一致で探すとき、これらに偶然当たって落ちないようにする（#1225）。ほかの文字は変えない。
    /// </summary>
    public static string StripTimingFractions(string text) => TimingFractionPattern().Replace(text, "");

    /// <summary>
    /// GUID を取り除いた text に fragment が（部分一致で）含まれるか。fragment 自身が GUID なら、取り除かずに探す。
    /// fragment が時刻（<c>:</c> を含む）でなければ、<see cref="StripTimingFractions"/> もしてから探す。
    /// </summary>
    public static bool ContainsOutsideIds(string text, string fragment) =>
        Guid.TryParse(fragment, out _)
            ? text.Contains(fragment, StringComparison.OrdinalIgnoreCase)
            : StripGuids(fragment.Contains(':') ? text : StripTimingFractions(text)).Contains(fragment, StringComparison.Ordinal);

    /// <summary>GUID を取り除いた text に、word が単語の境（\b）で含まれるか。word 自身が GUID なら、取り除かずに（大文字小文字を区別せずに）探す。</summary>
    public static bool ContainsWordOutsideIds(string text, string word) =>
        Guid.TryParse(word, out _)
            ? Regex.IsMatch(text, $@"\b{Regex.Escape(word)}\b", RegexOptions.IgnoreCase)
            : Regex.IsMatch(StripGuids(text), $@"\b{Regex.Escape(word)}\b");

    /// <summary>
    /// 日付・時刻（ISO 8601 と PostgreSQL の timestamptz の文字の形）。<c>2026-12-13</c>、<c>2026-12-17T08:23:52.13+09:00</c>、
    /// <c>2026-12-17 08:23:52.123456+00</c>、<c>09:30</c> などを1つの塊として取る。
    /// </summary>
    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}(?:[T ]\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?(?:Z|[+-]\d{2}(?::?\d{2})?)?)?|\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?")]
    private static partial Regex DateTimePattern();

    [GeneratedRegex("^[0-9A-Za-z]+$")]
    private static partial Regex PlainNumberPattern();

    /// <summary>
    /// 数字の番号・金額（患者番号 <c>13</c>、金額 <c>48217</c> など）が text に「その値として」出ているか（#705）。
    /// 部分一致にすると、日付・時刻・連番・ハッシュの16進・GUID の数字の並びと偶然重なった日にだけ落ちる（#703：患者番号 13 と日付、
    /// 2026-12-17 の main の CI：金額 48217 と監査の行のハッシュ）。そこで、
    /// (1) GUID と日付・時刻の塊を空白に置き換え（空白なので前後の文字はつながらない）、
    /// (2) 前後が半角の英数字でない所に value が出ているかを見る。
    /// 前後が日本語・記号・空白・引用符なら出ていると数える（<c>\b</c> と違い、<c>番号13を</c> も <c>number=13</c> も見つける）。
    /// value は半角の英数字だけに限る（記号を含む値は、取り除く塊と重なって隠れうるので、この部品では扱わない）。
    /// </summary>
    public static bool ContainsNumber(string text, string value)
    {
        if (!PlainNumberPattern().IsMatch(value))
            throw new ArgumentException($"ContainsNumber は半角の英数字だけの値に使う（値の長さ {value.Length}）。", nameof(value));
        var stripped = DateTimePattern().Replace(StripGuids(text), " ");
        return Regex.IsMatch(stripped, $"(?<![0-9A-Za-z]){value}(?![0-9A-Za-z])");
    }

    /// <summary>番号・金額が text に出ていないこと（<see cref="ContainsNumber"/>）。出ていれば落とす。失敗の文には text を出さない。</summary>
    public static void AssertNumberNotShown(string value, string text, string? what = null)
    {
        if (ContainsNumber(text, value))
            throw new Xunit.Sdk.XunitException($"{what ?? "本文"}に {value} が出ている");
    }

    /// <summary>GUID の外に fragment が含まれていないこと（応答の本文の確かめ用）。</summary>
    public static void AssertDoesNotContainOutsideIds(string fragment, string text, string? what = null)
    {
        if (ContainsOutsideIds(text, fragment))
            throw new Xunit.Sdk.XunitException($"{what ?? "本文"}に {fragment} が出ている");
    }
}
