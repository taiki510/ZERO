using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Zero.Modules.Access;

/// <summary>
/// 利用者ID（ログインで打つ文字列。docs/specs/authentication.md 3.1節）。医療機関の中で一意（DB の一意制約
/// <c>(tenant_id, login_id)</c>）。大文字と小文字を区別しない（入力を小文字にそろえて保存・比較する）ので、
/// 大文字小文字の違いで別の利用者を作れない（NFR-001 の2）。内部の識別子（<see cref="Zero.Kernel.Identifiers.UserId"/>）とは別。
/// 形式：半角の英小文字・数字・点・下線・ハイフンで3〜64文字、先頭は英小文字か数字。DB でも同じ形式を CHECK 制約で守る。
/// </summary>
internal sealed partial record LoginId
{
    /// <summary>DB の CHECK 制約と同じ正規表現。</summary>
    internal const string Pattern = "^[a-z0-9][a-z0-9._-]{2,63}$";

    internal const string SharingError = "この利用者IDは、何人かで共有するものに見えます。1人ずつの利用者IDにしてください（例：姓と名を点でつなぐ）。";

    private LoginId(string value) => Value = value;

    public string Value { get; }

    /// <summary>
    /// 共有を思わせる利用者IDか（docs/specs/staff-administration.md 6.2、NFR-010 の1）。全体が役割の名前か、その後ろに数字だけを付けたもの。
    /// 新しく作るとき（登録の口と --create-initial-admin）だけ断る。ログインと取り込みでは見ない（既にある人が入れなくなり、正しい書き出しが戻せなくなる）。
    /// </summary>
    public bool SuggestsSharing => Shared().IsMatch(Value);

    public static bool TryParse(string? text, [NotNullWhen(true)] out LoginId? id)
    {
        var normalized = text?.Trim().ToLowerInvariant();
        if (normalized is not null && Format().IsMatch(normalized))
        {
            id = new LoginId(normalized);
            return true;
        }

        id = null;
        return false;
    }

    public static LoginId Parse(string text) =>
        TryParse(text, out var id) ? id : throw new FormatException("利用者IDの形式が正しくありません（半角の英小文字・数字・点・下線・ハイフンで3〜64文字）。");

    public override string ToString() => Value;

    [GeneratedRegex(Pattern, RegexOptions.CultureInvariant)]
    private static partial Regex Format();

    [GeneratedRegex(@"^(admin|administrator|root|guest|user|system|operator|support|staff|doctor|nurse|reception)[0-9]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Shared();
}
