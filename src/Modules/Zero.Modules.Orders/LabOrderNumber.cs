using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Orders;

/// <summary>
/// 検査の依頼番号（docs/specs/specimen-collection.md 3.1）。医療機関ごとの連番の本体に Damm の検査用の数字を1桁付けた値。文字の形は K と7桁（7桁までは先頭を 0 で埋め、
/// 超えたら桁が増える）。採取の紙に刷り、検査会社の結果のファイルに戻ってくる。患者番号と見分けるため、K のない数字は番号として読まない。
/// 素の long・string で受け渡さない。別の医療機関に同じ番号があるので、番号だけで指示を決めない（必ず医療機関の中で引く。4.4.2）。
/// </summary>
public readonly partial record struct LabOrderNumber
{
    /// <summary>本体の上限（9桁）。DB の CHECK（number が10桁まで）と、文字の書式（10桁まで）と同じ。</summary>
    public const long MaxBody = 999_999_999;

    private const int PaddedDigits = 7;

    private LabOrderNumber(long value) => Value = value;

    public long Value { get; }

    /// <summary>連番の本体（1〜<see cref="MaxBody"/>）から作る。範囲の外は例外。</summary>
    internal static LabOrderNumber FromBody(long body)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(body, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(body, MaxBody);
        return new LabOrderNumber((body * 10) + Damm.CheckDigit(body));
    }

    /// <summary>連番の本体（検査用の数字を除いた部分）。</summary>
    internal long Body => Value / 10;

    /// <summary>数値から変える。範囲の外と、検査用の数字の誤りは false。</summary>
    internal static bool TryFromValue(long value, out LabOrderNumber result)
    {
        var valid = value / 10 is >= 1 and <= MaxBody && Damm.IsValid(value);
        result = valid ? new LabOrderNumber(value) : default;
        return valid;
    }

    /// <summary>DB の番号の列から変える（CHECK が範囲と検査用の数字を守っている）。合わない値は例外。</summary>
    internal static LabOrderNumber FromValue(long value) =>
        TryFromValue(value, out var result) ? result : throw new ArgumentOutOfRangeException(nameof(value), "検査の依頼番号ではない値です。");

    /// <summary>
    /// 職員が打った文字を読む。全角は半角に直し、空白とハイフンは除き、小文字の k も受ける。K のないもの（患者番号との打ち違い）、桁の足りないもの、
    /// 検査用の数字の誤り、正規化できない文字（U+FFFE、対でないサロゲート）は false。
    /// </summary>
    public static bool TryParse([NotNullWhen(true)] string? text, out LabOrderNumber result)
    {
        result = default;
        return TypedNumberText.TryNormalize(text, out var normalized)
            && TryParseExact(normalized.StartsWith('k') ? string.Concat("K", normalized.AsSpan(1)) : normalized, out result);
    }

    /// <summary>
    /// 書いてあるとおりの形だけを読む（検査会社の結果のファイル。4.4.1）。小文字・前後の空白・K のない数字・検査用の数字の誤りは false。同じ番号の書き方は1つだけ（8桁以上で先頭の 0 を許さない）。
    /// </summary>
    internal static bool TryParseExact([NotNullWhen(true)] string? text, out LabOrderNumber result)
    {
        result = default;
        return text is not null
            && Pattern().IsMatch(text)
            && TryFromValue(long.Parse(text.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture), out result);
    }

    public override string ToString() => "K" + Value.ToString(CultureInfo.InvariantCulture).PadLeft(PaddedDigits, '0');

    // 7桁、または先頭が 0 でない8〜10桁。末尾は \z（$ は末尾の改行の前でも一致する。PR #282）。
    [GeneratedRegex(@"^K([0-9]{7}|[1-9][0-9]{7,9})\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
