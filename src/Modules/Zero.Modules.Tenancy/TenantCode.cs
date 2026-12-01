using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Zero.Modules.Tenancy;

/// <summary>
/// 医療機関コード（docs/specs/tenant-isolation.md 3.3・4.1節）。ログインで医療機関を選ぶ短いコードで、全体で一意。
/// 形式：半角の英小文字・数字・ハイフンで3〜32文字、先頭は英小文字か数字。入力の英大文字は小文字にそろえる。
/// DB でも同じ形式を CHECK 制約で守る（<see cref="Pattern"/>）。医療機関IDではない。
/// </summary>
public sealed partial record TenantCode
{
    /// <summary>DB の CHECK 制約と同じ正規表現。</summary>
    internal const string Pattern = "^[a-z0-9][a-z0-9-]{2,31}$";

    private TenantCode(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse(string? text, [NotNullWhen(true)] out TenantCode? code)
    {
        var normalized = text?.Trim().ToLowerInvariant();
        if (normalized is not null && Format().IsMatch(normalized))
        {
            code = new TenantCode(normalized);
            return true;
        }

        code = null;
        return false;
    }

    public static TenantCode Parse(string text) =>
        TryParse(text, out var code) ? code : throw new FormatException("医療機関コードの形式が正しくありません（半角の英小文字・数字・ハイフンで3〜32文字）。");

    public override string ToString() => Value;

    [GeneratedRegex(Pattern, RegexOptions.CultureInvariant)]
    private static partial Regex Format();
}

/// <summary>医療機関の状態。DB では text（'active'・'inactive' だけを CHECK で許す）。</summary>
public enum TenantStatus
{
    Active,
    Inactive,
}
