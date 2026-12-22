using System.Text.RegularExpressions;

namespace Zero.Modules.Orders;

/// <summary>
/// 検査結果への対応の値の決まり（docs/specs/lab-result-followups.md 5節・6節）。API の入口（<see cref="LabResultsEndpoints"/>）と、医療機関の書き出しの取り込み
/// （<see cref="OrdersPortableSection"/>。12節）が同じ関数を呼ぶ（書き出しを、境界の守りを迂回する別の入口にしない。入口が通した値を取り込みで拒まない）。
/// </summary>
internal static partial class LabFollowUpRules
{
    public const string ContactHandling = "contact";
    public const string ExplainAtVisitHandling = "explain_at_visit";
    public const string ExplainedAtVisitMethod = "explained_at_visit";

    /// <summary>連絡・対応の方法（5.3）。</summary>
    public static readonly IReadOnlyList<string> Methods = ["phone", "letter", "in_person", ExplainedAtVisitMethod, "other"];

    /// <summary>連絡の試みの結果（5.3）。</summary>
    public static readonly IReadOnlyList<string> Results = ["reached", "not_reached", "message_left", "wrong_number", "other"];

    /// <summary>種類の担当の職種（5.1）。</summary>
    public static readonly IReadOnlyList<string> AssigneeRoles = ["nurse", "clerk", "physician"];

    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    [GeneratedRegex(@"^[a-z][a-z0-9_]{1,31}\z", RegexOptions.CultureInvariant)]
    private static partial Regex KindCodePattern();

    /// <summary>種類の符号（英小文字で始まる英小文字・数字・下線の2〜32文字）。</summary>
    public static bool IsValidKindCode(string code) => KindCodePattern().IsMatch(code);

    /// <summary>種類の名前（空白だけでない1〜30文字。制御文字・見えない文字・向きを変える文字なし）。</summary>
    public static bool IsValidKindName(string name) =>
        name.Trim().Length != 0 && name.Length <= 30 && !name.Any(char.IsControl) && !LabTextRules.HasInvisibleOrBidi(name);

    /// <summary>種類の担当の職種（受診時に説明は医師だけ。5.1）。</summary>
    public static bool IsValidAssigneeRole(string role, string? handling) =>
        AssigneeRoles.Contains(role) && (handling != ExplainAtVisitHandling || role == "physician");

    /// <summary>職員が手で入れる文字（指示のメモ・記録のメモ・理由・確かめのメモ）：1〜500文字、空白だけでない、改行・タブのほかの制御文字と見えない文字・向きを変える文字なし。</summary>
    public static bool IsValidText(string text) =>
        LabTextRules.IsValidReasonText(text) && !LabTextRules.IsBlankReason(text) && !LabTextRules.HasInvisibleOrBidi(text);

    /// <summary>説明した日時の日本の日付が、受付の診療日と同じ（6.2 の7・6.4 の3。HZ-578）。</summary>
    public static bool IsOnVisitDay(DateTimeOffset occurredAt, DateOnly serviceDate) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(occurredAt, Tokyo).DateTime) == serviceDate;

    /// <summary>連絡・対応の日時が、指示の1日前より前（5.3。記録の口だけが 400 occurred-before-instruction で拒む。取り込みでは確かめない）。</summary>
    public static bool IsBeforeInstruction(DateTimeOffset occurredAt, DateTimeOffset instructedAt) => occurredAt < instructedAt.AddDays(-1);

    /// <summary>取消の知らせ・取り込めていない訂正を確かめてよい職種か（担当の職種か医師。6.6a の5・6.7）。</summary>
    public static bool IsAssigneeOrPhysician(IReadOnlySet<string> roles, string assigneeRole) => roles.Contains("physician") || roles.Contains(assigneeRole);

    /// <summary>訂正の印を確かめてよい職種か（医師、または担当が看護師・医事職員の種類なら看護師。6.6 の4）。</summary>
    public static bool MayAckCorrection(IReadOnlySet<string> roles, string assigneeRole) =>
        roles.Contains("physician") || (roles.Contains("nurse") && assigneeRole is "nurse" or "clerk");
}
