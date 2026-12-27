using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Access;

/// <summary>画面の申告と、セッションの利用者を照らした結果。</summary>
internal enum ScreenUserCheck
{
    /// <summary>申告がない（画面が誰を表示しているか分からない）。</summary>
    Missing,

    /// <summary>セッションの利用者と完全には一致しない（別の利用者、別の医療機関の同じ利用者ID、形の崩れた値、値が2つ以上）。</summary>
    Mismatched,

    /// <summary>セッションの利用者と一致する。</summary>
    Matched,
}

/// <summary>
/// 「この画面が表示している利用者」の申告（docs/specs/session-user-match.md 3節、ADR-0067、#1287）。
/// 1つのブラウザのタブは Cookie を分け合うので、別のタブで別の利用者がログインすると、前の利用者の画面の要求が後の利用者の Cookie で届く。
/// それを断るためだけに使う。<b>認証の値ではない</b>：誰の操作かは Cookie のセッションだけで決め、申告を許す理由・記録する人には使わない。
/// </summary>
internal sealed partial class ScreenUserClaim
{
    public const string Header = "X-Zero-Screen-User";
    public const string MismatchType = "urn:zero:problem:session-user-mismatch";
    public const string RequiredType = "urn:zero:problem:screen-user-required";

    private readonly StringValues _claimed;
    private readonly string _tenantCode;

    private ScreenUserClaim(StringValues claimed, string tenantCode)
    {
        _claimed = claimed;
        _tenantCode = tenantCode;
    }

    /// <summary>要求の申告を読む。<paramref name="tenantCode"/> は、いまのセッションの医療機関コード（Cookie の値）。</summary>
    public static ScreenUserClaim Read(HttpRequest request, string tenantCode) => new(request.Headers[Header], tenantCode);

    /// <summary>セッションの利用者と照らす。医療機関コードも比べる（別の医療機関に同じ利用者ID があるため）。値は直さずに比べる。</summary>
    public ScreenUserCheck Check(LoginId loginId) => _claimed.Count switch
    {
        0 => ScreenUserCheck.Missing,
        1 when string.Equals(_claimed[0], $"{_tenantCode}/{loginId.Value}", StringComparison.Ordinal) => ScreenUserCheck.Matched,
        _ => ScreenUserCheck.Mismatched,
    };

    /// <summary>
    /// 断る応答。セッションは終えず、Cookie も消さない（後の利用者のセッションは正しい）。本文に、いまの利用者も申告の値も入れない。
    /// 拒否の記録・監査ログには残さず（権限の拒否ではない。3.4節）、アプリのログに口の型とセッションの利用者の内部IDだけを出す。
    /// </summary>
    public static IResult Refuse(HttpContext context, ScreenUserCheck check, UserId sessionUser)
    {
        var logger = context.RequestServices.GetRequiredService<ILogger<ScreenUserClaim>>();
        var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "（経路なし）";
        if (check == ScreenUserCheck.Missing)
        {
            LogMissing(logger, route, sessionUser.Value);
            return Results.Problem(type: RequiredType, title: "画面が表示している利用者が分かりません。画面を読み直してください", statusCode: StatusCodes.Status400BadRequest);
        }

        LogMismatched(logger, route, sessionUser.Value);
        return Results.Problem(type: MismatchType, title: "この画面の利用者は、いまログインしている利用者と違います", statusCode: StatusCodes.Status401Unauthorized);
    }

    [LoggerMessage(EventId = 8341, Level = LogLevel.Information, Message = "画面が表示している利用者の申告がないため、{Route} を断りました（セッションの利用者 {UserId}）。")]
    private static partial void LogMissing(ILogger logger, string route, Guid userId);

    [LoggerMessage(EventId = 8342, Level = LogLevel.Information, Message = "画面の利用者とセッションの利用者が違うため、{Route} を断りました（セッションの利用者 {UserId}）。")]
    private static partial void LogMismatched(ILogger logger, string route, Guid userId);
}
