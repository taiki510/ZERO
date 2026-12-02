using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel.Http;

namespace Zero.Modules.Access;

/// <summary>ログインの入口の目印（tenant-isolation.md 3.3節の2）。この入口では、ミドルウェアがいまの医療機関を設定しない。</summary>
public sealed class LoginEntranceMetadata
{
    internal LoginEntranceMetadata()
    {
    }
}

/// <summary>
/// セッションの無操作の時刻を進めないエンドポイントの目印（web-shell.md 3節の必須事項3）。
/// セッションの確認・ロック・ログアウト・ログインと、存在しないAPIへの応答に付ける。
/// </summary>
public sealed class DoesNotExtendSessionMetadata
{
    public static readonly DoesNotExtendSessionMetadata Instance = new();

    private DoesNotExtendSessionMetadata()
    {
    }
}

internal sealed record LoginRequest(string? TenantCode, string? UserId, string? Password, string? SecondFactorCode);

internal sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

internal sealed record PasswordResetRequest(string? IdentityVerificationMethod);

/// <summary>認証のAPI（docs/specs/authentication.md 7節）。</summary>
internal static class AuthEndpoints
{
    public const string AdminPolicy = "zero.admin";
    public const string SessionPolicy = "zero.session";
    public const string PasswordChangePolicy = "zero.password_change";
    public const string WorkspacePolicy = "zero.workspace";

    /// <summary>偽造リクエスト対策：画面が読んでヘッダーで返すトークンの Cookie（HttpOnly でない）。</summary>
    public const string RequestTokenCookie = "XSRF-TOKEN";

    public const string RequestTokenHeader = "X-XSRF-TOKEN";

    private const int IdentityVerificationMethodMaxLength = 200;

    public static void Map(IEndpointRouteBuilder api)
    {
        // 偽造リクエスト対策は、ここでエンドポイントごとに付けず、/api のまとまり全体に既定で付ける（RequireAntiforgeryForWrites。
        // 付け忘れを防ぐ。セキュリティレビュー R-1）。GET 以外のすべてのエンドポイントに付いていることは試験（AuthDesignTests）が列挙で確かめる。
        var auth = api.MapGroup("/auth");
        auth.MapGet("/session", GetSession).AllowAnonymous().WithMetadata(DoesNotExtendSessionMetadata.Instance);
        // 認証なしの入口なので、同時に処理する数に上限をかける（#147。超えた要求は照合にもDBにも進まず 429）。
        auth.MapPost("/login", LoginAsync).AllowAnonymous().RequireRateLimiting(AnonymousEntranceLimits.LoginPolicy)
            .WithMetadata(new LoginEntranceMetadata(), DoesNotExtendSessionMetadata.Instance);
        auth.MapPost("/logout", LogoutAsync).AllowAnonymous().WithMetadata(DoesNotExtendSessionMetadata.Instance);
        auth.MapPost("/lock", LockAsync).RequireAuthorization(SessionPolicy).WithMetadata(DoesNotExtendSessionMetadata.Instance);

        // 画面で入力などの操作が続いていることを知らせ、無操作の時刻を進める（authentication.md 3.3節の5）。業務画面に進めるセッションだけ
        // （既定の方針）。ロック中は 403 で、時刻も進めない。
        auth.MapPost("/activity", () => Results.NoContent());
        auth.MapPost("/password", ChangePasswordAsync).RequireAuthorization(PasswordChangePolicy);
        auth.MapPut("/second-factor/{userId}", EnrolSecondFactorAsync).RequireAuthorization(AdminPolicy);
        auth.MapDelete("/second-factor/{userId}", RemoveSecondFactorAsync).RequireAuthorization(AdminPolicy);
        api.MapPost("/admin/users/{userId}/password-reset", ResetPasswordAsync).RequireAuthorization(AdminPolicy);
    }

    /// <summary>GET・HEAD・OPTIONS 以外の要求で、偽造リクエスト対策のトークンを確かめる（まとまりに付ける既定の確かめ）。</summary>
    internal static ValueTask<object?> ValidateAntiforgeryForWrites(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        HttpMethods.IsGet(context.HttpContext.Request.Method) || HttpMethods.IsHead(context.HttpContext.Request.Method) || HttpMethods.IsOptions(context.HttpContext.Request.Method)
            ? next(context)
            : ValidateAntiforgery(context, next);

    // ---- 偽造リクエスト対策（ADR-0005。ログインの偽造も対象） ----

    /// <summary>
    /// 認可の後（エンドポイントの手前）で確かめる。認証していない要求は認可が先に 401 にするので、ここには来ない。
    /// トークンがない・別のブラウザのもの・別のセッションのものなら 400。
    /// </summary>
    private static async ValueTask<object?> ValidateAntiforgery(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var antiforgery = context.HttpContext.RequestServices.GetRequiredService<IAntiforgery>();
        try
        {
            await antiforgery.ValidateRequestAsync(context.HttpContext);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.Problem(title: "要求を受け付けられませんでした（偽造リクエスト対策のトークンが正しくありません）", statusCode: StatusCodes.Status400BadRequest);
        }

        return await next(context);
    }

    /// <summary>いまの利用者（なければ匿名）に結びついた、偽造リクエスト対策のトークンを渡す。</summary>
    internal static void IssueRequestToken(HttpContext context)
    {
        var tokens = context.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(context);
        context.Response.Cookies.Append(RequestTokenCookie, tokens.RequestToken!, new CookieOptions
        {
            HttpOnly = false, // 画面が読んでヘッダーで返す
            SameSite = SameSiteMode.Strict,
            Secure = context.Request.IsHttps,
            Path = "/",
        });
    }

    // ---- エンドポイント ----

    /// <summary>
    /// いまのセッション。ログイン済み 200、ロック中 200（locked: true。氏名・権限は返さない）、
    /// 再設定の後で新しいパスワードが要る 403、未ログイン・失効 401。無操作の時刻は進めない。
    /// </summary>
    private static IResult GetSession(HttpContext context)
    {
        IssueRequestToken(context);
        return SessionReply(context.User);
    }

    internal static IResult SessionReply(ClaimsPrincipal user)
    {
        var state = user.FindFirstValue(SessionClaims.State);
        var loginId = user.FindFirstValue(SessionClaims.LoginId);
        var tenantCode = user.FindFirstValue(SessionClaims.TenantCode);
        return state switch
        {
            SessionClaims.ActiveState => Results.Ok(new
            {
                userId = loginId,
                displayName = user.FindFirstValue(SessionClaims.DisplayName),
                tenantCode,
                // 画面の出し分けの補助（ADR-0005）。サーバーは要求ごとに操作の認可をかける。職種のない利用者は空（NFR-008 の3）。
                permissions = OperationPolicy.StaticPermissions(SessionClaims.Roles(user)),
                idleTimeoutSeconds = int.Parse(user.FindFirstValue(SessionClaims.IdleSeconds)!, System.Globalization.CultureInfo.InvariantCulture),
            }),
            SessionClaims.LockedState => Results.Ok(new { locked = true, userId = loginId, tenantCode }),
            SessionClaims.PasswordChangeState => Results.Json(new { passwordChangeRequired = true, userId = loginId, tenantCode }, statusCode: StatusCodes.Status403Forbidden),
            _ => Results.Problem(title: "ログインしていません", statusCode: StatusCodes.Status401Unauthorized),
        };
    }

    private static IResult LoginFailed() => Results.Problem(title: "ログインできませんでした", statusCode: StatusCodes.Status401Unauthorized);

    private static async Task<IResult> LoginAsync(LoginRequest body, HttpContext context, AuthService auth, TimeProvider clock, CancellationToken cancellationToken)
    {
        var address = context.Connection.RemoteIpAddress?.ToString();

        // ログイン済みの Cookie（ロック中を含む）があれば、まずそのセッションを終える。成功すれば新しい Cookie に置き換わり、
        // 失敗しても前の利用者のセッションには戻らない（前の医療機関を引き継がない。tenant-isolation.md 3.3節の2）。
        // 前のセッションの医療機関はこの要求の医療機関と違いうるので、別の範囲で終える（要求の接続を開く前に済ませ、2本を同時に持たない）。
        if (SessionClaims.Read(context.User) is { } previous)
        {
            await using (var scope = context.RequestServices.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<AuthService>().EndAsync(previous.Tenant, previous.Session, "replaced", address, cancellationToken);
            }

            await SignOutAsync(context);
            // この要求の残りは、前の利用者のものとして扱わない（監査ログの「操作した者」に前の利用者を出さない。#86）。
            context.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity());
        }

        var outcome = await auth.LoginAsync(body.TenantCode, body.UserId, body.Password, body.SecondFactorCode, address, cancellationToken);
        if (outcome is not LoginOutcome.Succeeded success)
        {
            return LoginFailed();
        }

        var now = clock.GetUtcNow();
        var principal = SessionClaims.ForCookie(success.Tenant, success.TenantCode, success.Session, success.User);
        await context.SignInAsync(SessionClaims.Scheme, principal, new AuthenticationProperties
        {
            IsPersistent = false, // ブラウザに長期のトークンを置かない（ADR-0005）
            AllowRefresh = false,
            IssuedUtc = now,
            ExpiresUtc = now + AuthPolicy.AbsoluteSessionLifetime,
        });

        var state = success.Kind == SessionKind.Full ? SessionState.Active : SessionState.PasswordChangeRequired;
        context.User = AccessMiddleware.WithState(principal, new ValidatedSession(state, success.LoginId, success.DisplayName, success.Staff, success.Roles, success.IdleLockAfter));
        IssueRequestToken(context);
        return SessionReply(context.User);
    }

    private static async Task<IResult> LogoutAsync(HttpContext context, AuthService auth, CancellationToken cancellationToken)
    {
        if (SessionClaims.Read(context.User) is { } current)
        {
            await auth.EndCurrentTenantSessionAsync(current.Session, "logout", context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        }

        await SignOutAsync(context);
        return Results.NoContent();
    }

    private static async Task<IResult> LockAsync(HttpContext context, AuthService auth, CancellationToken cancellationToken)
    {
        var current = SessionClaims.Read(context.User)!.Value;
        await auth.LockAsync(current.Session, context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> ChangePasswordAsync(ChangePasswordRequest body, HttpContext context, AuthService auth, CancellationToken cancellationToken)
    {
        var current = SessionClaims.Read(context.User)!.Value;
        var (result, reason) = await auth.ChangePasswordAsync(current.Session, current.User, body.CurrentPassword, body.NewPassword, context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        return result switch
        {
            AuthService.ChangePasswordResult.Changed => Results.NoContent(),
            AuthService.ChangePasswordResult.Rejected => Results.ValidationProblem(new Dictionary<string, string[]> { ["newPassword"] = [reason!] }),
            _ => Results.Problem(title: "いまのパスワードを確かめられませんでした", statusCode: StatusCodes.Status403Forbidden),
        };
    }

    private static async Task<IResult> ResetPasswordAsync(string userId, PasswordResetRequest body, HttpContext context, AuthService auth, CancellationToken cancellationToken)
    {
        var method = body.IdentityVerificationMethod?.Trim();
        if (string.IsNullOrEmpty(method) || method.Length > IdentityVerificationMethodMaxLength)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["identityVerificationMethod"] = [$"本人確認の方法を1〜{IdentityVerificationMethodMaxLength}文字で入力してください。"],
            });
        }

        if (!LoginId.TryParse(userId, out var target))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["userId"] = ["利用者IDの形式が正しくありません。"] });
        }

        var admin = SessionClaims.Read(context.User)!.Value.User;
        var reset = await auth.ResetPasswordAsync(admin, target, method, context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        return reset.Outcome switch
        {
            AdminCredentialOutcome.NotFound => NotFoundResults.NotFound(),
            AdminCredentialOutcome.NeedsAnotherAdmin => NeedsAnotherAdmin(),

            // 仮の値は、本人の2つ目の要素と合わせたときだけ、新しいパスワードを決めるためのセッションになる（authentication.md 7.4節）。
            _ => Results.Ok(new { resetCode = reset.Value.Code, expiresAt = reset.Value.ExpiresAt }),
        };
    }

    /// <summary>同じ管理者が、同じ利用者のパスワードの再設定と2つ目の要素の登録の両方を行おうとした（なりすましの防止）。</summary>
    private static IResult NeedsAnotherAdmin() => Results.Problem(
        title: "この利用者の2つ目の要素（またはパスワード）を、あなたが登録（再設定）したばかりです。もう一方は別の管理者が行ってください。",
        statusCode: StatusCodes.Status409Conflict);

    private static async Task<IResult> EnrolSecondFactorAsync(string userId, HttpContext context, AuthService auth, CancellationToken cancellationToken)
    {
        if (!LoginId.TryParse(userId, out var target))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["userId"] = ["利用者IDの形式が正しくありません。"] });
        }

        var current = SessionClaims.Read(context.User)!.Value;
        var result = await auth.EnrolSecondFactorAsync(current.User, target, context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        if (result.Outcome != AdminCredentialOutcome.Done)
        {
            return result.Outcome == AdminCredentialOutcome.NotFound ? NotFoundResults.NotFound() : NeedsAnotherAdmin();
        }

        var enrolled = result.Value;

        // 本人がその場で認証アプリに読み込ませる。応答は記録に残さない（ログに出さない）。
        return Results.Ok(new
        {
            secret = OneTimeCode.ToBase32(enrolled.Secret),
            otpauthUri = OneTimeCode.OtpAuthUri(enrolled.Secret, current.TenantCode, enrolled.LoginId),
        });
    }

    private static async Task<IResult> RemoveSecondFactorAsync(string userId, HttpContext context, AuthService auth, CancellationToken cancellationToken)
    {
        if (!LoginId.TryParse(userId, out var target))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["userId"] = ["利用者IDの形式が正しくありません。"] });
        }

        var admin = SessionClaims.Read(context.User)!.Value.User;
        return await auth.RemoveSecondFactorAsync(admin, target, context.Connection.RemoteIpAddress?.ToString(), cancellationToken)
            ? Results.NoContent()
            : NotFoundResults.NotFound();
    }

    /// <summary>Cookie を消し、匿名の利用者に結びついた偽造リクエスト対策のトークンを渡し直す（次のログインで使う）。</summary>
    private static async Task SignOutAsync(HttpContext context)
    {
        await context.SignOutAsync(SessionClaims.Scheme);
        context.User = new ClaimsPrincipal(new ClaimsIdentity());
        IssueRequestToken(context);
    }
}
