using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Text.Json;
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

/// <summary>2つ目の要素の登録・再登録（#84 の実装C、staff-administration.md 8.2）。本人確認の方法は必須（記録に残す）。</summary>
internal sealed record SecondFactorEnrolRequest(string? IdentityVerificationMethod);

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
        // 認証なしの入口なので、回数と同時実行数に上限をかける（#146・#147。authentication.md 12.3節）。エンドポイントの方針は
        // 接続元ごとの制限（L1）の1つだけで、認証・偽造リクエスト対策・本文の読み取りより前に断る。（医療機関コード、ログインID）ごとの
        // 制限（L2）と照合の同時実行数の上限は、ハンドラーの中で取る。超えた要求は照合にもDBにも記録にも進まず 429。
        auth.MapPost("/login", LoginAsync).AllowAnonymous().RequireLoginSourceLimit(api.ServiceProvider)
            .WithMetadata(new LoginEntranceMetadata(), DoesNotExtendSessionMetadata.Instance);
        auth.MapPost("/logout", LogoutAsync).AllowAnonymous().WithMetadata(DoesNotExtendSessionMetadata.Instance);
        auth.MapPost("/lock", LockAsync).RequireAuthorization(SessionPolicy).WithMetadata(DoesNotExtendSessionMetadata.Instance).AllowWhileReviewing();

        // 画面で入力などの操作が続いていることを知らせ、無操作の時刻を進める（authentication.md 3.3節の5）。業務画面に進めるセッションだけ
        // （既定の方針）。ロック中は 403 で、時刻も進めない。
        auth.MapPost("/activity", () => Results.NoContent()).AllowWhileReviewing();
        auth.MapPost("/password", ChangePasswordAsync).RequireAuthorization(PasswordChangePolicy).AllowWhileReviewing(); // 見直し役は仮のパスワードで入るので、変更を通さないと見直しへ進めない
        auth.MapPut("/second-factor/{userId}", EnrolSecondFactorAsync).RequireAuthorization(AdminPolicy).AllowWhileReviewing();
        auth.MapDelete("/second-factor/{userId}", RemoveSecondFactorAsync).RequireAuthorization(AdminPolicy).AllowWhileReviewing();
        api.MapPost("/admin/users/{userId}/password-reset", ResetPasswordAsync).RequireAuthorization(AdminPolicy).AllowWhileReviewing();

        // パスワードを変えずに、失敗のロックだけを解く（#146、authentication.md 12.6節）。
        api.MapPost("/admin/users/{userId}/unlock", UnlockAsync).RequireAuthorization(AdminPolicy).AllowWhileReviewing();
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
        var environment = SessionClaims.Environment(user);
        return state switch
        {
            SessionClaims.ActiveState => Results.Ok(new
            {
                userId = loginId,
                displayName = user.FindFirstValue(SessionClaims.DisplayName),
                // 画面が「あなたが入力しました」を、表示名でなく職員IDの一致で決めるため（questionnaire-intake.md 17.6、#546）。自分のIDだけを返す。
                staffId = user.FindFirstValue(SessionClaims.Staff),
                tenantCode,
                // 帯1に出す職種の名前（UI-2-2、#185）。画面が権限の一覧から職種を推し量らないように、サーバーが職種そのものを返す。
                // 並びは職種の定義の順（医師・看護師・管理栄養士・医事職員・管理者）。職種のない利用者は空。ロック中の応答には含めない。
                roles = SessionRoleNames(SessionClaims.Roles(user)),
                // 画面の出し分けの補助（ADR-0005）。サーバーは要求ごとに操作の認可をかける。職種のない利用者は空（NFR-008 の3）。
                // 戻した環境の見直しの間は、見直しに要る権限だけにする（db-backup-restore.md 6.2）。
                permissions = environment is { Reviewing: true }
                    ? StaffDoorEndpoints.Reviewing(OperationPolicy.StaticPermissions(SessionClaims.Roles(user)))
                    : OperationPolicy.StaticPermissions(SessionClaims.Roles(user)),
                idleTimeoutSeconds = int.Parse(user.FindFirstValue(SessionClaims.IdleSeconds)!, System.Globalization.CultureInfo.InvariantCulture),
                // 戻した環境であることと、その時点 T（authentication.md 7.1節、#1643）。始めからの環境でも項目を省かず null を返す（画面が、古いサーバーと見分ける）。
                environment = environment is null ? null : new
                {
                    phase = environment.Reviewing ? EnvironmentNotice.ReviewingPhase : EnvironmentNotice.OpenPhase,
                    restoredTo = environment.RestoredTo,
                },
            }),
            SessionClaims.LockedState => Results.Ok(new { locked = true, userId = loginId, tenantCode }),
            SessionClaims.PasswordChangeState => Results.Json(new { passwordChangeRequired = true, userId = loginId, tenantCode }, statusCode: StatusCodes.Status403Forbidden),
            _ => Results.Problem(title: "ログインしていません", statusCode: StatusCodes.Status401Unauthorized),
        };
    }

    /// <summary>セッションの応答の職種の名前（authentication.md 7.1節）。職種の定義の順に並べる。</summary>
    private static string[] SessionRoleNames(IReadOnlySet<StaffRole> roles) =>
        StaffRoles.All.Where(roles.Contains).Select(StaffRoles.Name).ToArray();

    private static IResult LoginFailed() => Results.Problem(title: "ログインできませんでした", statusCode: StatusCodes.Status401Unauthorized);

    /// <summary>
    /// ログインの入口（authentication.md 7.2節・12.3節）。ここに来た要求は、接続元ごとの制限（L1）と偽造リクエスト対策を通っている。
    /// 本文を 4 KiB まで読み、（医療機関コード、ログインID）ごとの制限（L2）、照合の同時実行数の上限の順に掛けてから照合する。
    /// ハンドラーが返す応答（200・401・403・503）は、入ってから最低応答時間が過ぎるまで返さない（12.7節の3）。待つ間は DB の接続も照合の枠も持たない。
    /// ハンドラーの中で断る 429 には最低応答時間を掛けない（安く断るため）。
    /// </summary>
    private static async Task<IResult> LoginAsync(HttpContext context, AuthService auth, LoginIdLimiter perLoginId, LoginVerificationGate gate,
        FamiliarSources familiar, IOptions<LoginProtectionOptions> protection, RateLimitRejectionLog rejections, TimeProvider clock, CancellationToken cancellationToken)
    {
        // 実時間（DI の時計は試験で止まっている。止まった時計で待つと終わらない）。
        var started = TimeProvider.System.GetTimestamp();
        var body = await ReadLoginBodyAsync(context.Request, cancellationToken);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        var request = body.Value!;
        var source = SourceKey.From(context.Connection.RemoteIpAddress);
        var key = LoginKey.From(request.TenantCode, request.UserId);
        if (!perLoginId.TryAcquire(key, source))
        {
            rejections.Count("zero.login.login-id");
            return TooManyRequests.Result(perLoginId.RetryAfter);
        }

        // 取れた枠は下の finally で1回だけ返す（using と finally の両方で返さない）。
        var lease = await gate.AcquireAsync(cancellationToken);
        if (!lease.IsAcquired)
        {
            lease.Dispose();
            rejections.Count("zero.login.verification");
            return TooManyRequests.Result(TooManyRequests.ConcurrencyRetryAfter);
        }

        try
        {
            var outcome = await VerifyAsync(context, auth, request, source, cancellationToken);
            if (outcome is not LoginOutcome.Succeeded success)
            {
                // 匿名の利用者に結びついたトークンを渡す（前のセッションを終えていても、次のログインで使える。#234）。
                IssueRequestToken(context);
                return outcome is LoginOutcome.EnvironmentNotOpen ? StaffDoorEndpoints.NotOpen() : LoginFailed();
            }

            familiar.Remember(key, source, success.SucceededAt);
            await SignInAsync(context, success, clock);
            return SessionReply(context.User);
        }
        finally
        {
            // 照合の枠を返してから（finally。どこで終わっても返す）、最低応答時間まで待つ（12.3節の14・15）。
            lease.Dispose();
            var remaining = protection.Value.MinimumResponse - TimeProvider.System.GetElapsedTime(started);
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining, TimeProvider.System, CancellationToken.None);
            }
        }
    }

    /// <summary>前のセッションを終え（7.2節の(1)。枠を取った後）、照合する。</summary>
    private static async Task<LoginOutcome> VerifyAsync(HttpContext context, AuthService auth, LoginRequest body, SourceKey source, CancellationToken cancellationToken)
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

            // ここではトークンを渡し直さない。偽造リクエスト対策の部品は、1つの要求の中で最初に作った要求用トークンを覚えていて、
            // 後で GetAndStoreTokens を呼び直しても同じもの（ここで作れば匿名の利用者のもの）を返す。ここで渡すと、ログインに成功しても
            // 新しいセッションに合わないトークンが画面に渡り、ロックを解いた後の書き込みがすべて 400 になる（#234）。
            // トークンは、成功なら SignInAsync が新しいセッションのものを、失敗なら LoginAsync が匿名のものを、1回だけ渡す。
            await SignOutAsync(context, issueRequestToken: false);
            // この要求の残りは、前の利用者のものとして扱わない（監査ログの「操作した者」に前の利用者を出さない。#86）。
            context.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity());
        }

        return await auth.LoginAsync(body.TenantCode, body.UserId, body.Password, body.SecondFactorCode, source, address, cancellationToken);
    }

    private static async Task SignInAsync(HttpContext context, LoginOutcome.Succeeded success, TimeProvider clock)
    {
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
        context.User = AccessMiddleware.WithState(principal, new ValidatedSession(state, success.LoginId, success.DisplayName, success.Staff, success.Roles, success.IdleLockAfter, success.Environment));
        IssueRequestToken(context);
    }

    private static readonly JsonSerializerOptions LoginJson = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// ログインの本文を読む（authentication.md 12.3節の6）。4 KiB を超えたら 413（大きな本文で解析に時間を使わせない）、
    /// JSON として読めなければ 400。
    /// </summary>
    private static async Task<(LoginRequest? Value, IResult? Problem)> ReadLoginBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength > LoginProtection.MaxBodyBytes)
        {
            return (null, Results.Problem(title: "要求の本文が大きすぎます", statusCode: StatusCodes.Status413PayloadTooLarge));
        }

        var buffer = new byte[LoginProtection.MaxBodyBytes + 1];
        var length = 0;
        int read;
        while (length < buffer.Length && (read = await request.Body.ReadAsync(buffer.AsMemory(length), cancellationToken)) > 0)
        {
            length += read;
        }

        if (length > LoginProtection.MaxBodyBytes)
        {
            return (null, Results.Problem(title: "要求の本文が大きすぎます", statusCode: StatusCodes.Status413PayloadTooLarge));
        }

        try
        {
            var value = JsonSerializer.Deserialize<LoginRequest>(buffer.AsSpan(0, length), LoginJson);
            return value is null
                ? (null, Results.Problem(title: "要求の本文を読めません", statusCode: StatusCodes.Status400BadRequest))
                : (value, null);
        }
        catch (JsonException)
        {
            return (null, Results.Problem(title: "要求の本文を読めません", statusCode: StatusCodes.Status400BadRequest));
        }
    }

    /// <summary>
    /// セッションを終える。認証なしの口なのでミドルウェアは照らさず、ここで同じ比べ方をする（session-user-match.md 3.2節）：画面の申告がいまの
    /// セッションの利用者と違えば、セッションを終えずに 401。申告がなければ（まだ誰にも結び付いていない画面）、いまのセッションを終える。
    /// </summary>
    private static async Task<IResult> LogoutAsync(HttpContext context, AuthService auth, CancellationToken cancellationToken)
    {
        if (SessionClaims.Read(context.User) is { } current)
        {
            if (ScreenUserClaim.Read(context.Request, current.TenantCode).Check(LoginId.Parse(context.User.FindFirstValue(SessionClaims.LoginId)!)) == ScreenUserCheck.Mismatched)
            {
                return ScreenUserClaim.Refuse(context, ScreenUserCheck.Mismatched, current.User);
            }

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
        var (result, reason) = await auth.ChangePasswordAsync(current.Session, current.User, body.CurrentPassword, body.NewPassword,
            SourceKey.From(context.Connection.RemoteIpAddress), context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        return result switch
        {
            AuthService.ChangePasswordResult.Changed => Results.NoContent(),
            AuthService.ChangePasswordResult.Rejected => Results.ValidationProblem(new Dictionary<string, string[]> { ["newPassword"] = [reason!] }),
            AuthService.ChangePasswordResult.SessionEnded => Results.Problem(title: "ログインが終わっています。ログインし直してください", statusCode: StatusCodes.Status401Unauthorized),
            _ => Results.Problem(title: "いまのパスワードを確かめられませんでした", statusCode: StatusCodes.Status403Forbidden),
        };
    }

    /// <summary>本人確認の方法（再設定と、2つ目の要素の登録・再登録で同じ決まり）。前後の空白を除いて1〜200文字。形が違う・保存できない文字があれば null。</summary>
    private static string? ReadIdentityVerification(string? text) =>
        text?.Trim() is { Length: > 0 and <= IdentityVerificationMethodMaxLength } method && RequestBody.IsStorable(method) ? method : null;

    private static IResult InvalidIdentityVerification() => Results.ValidationProblem(new Dictionary<string, string[]>
    {
        ["identityVerificationMethod"] = [$"本人確認の方法を1〜{IdentityVerificationMethodMaxLength}文字で入力してください。"],
    });

    private static async Task<IResult> ResetPasswordAsync(string userId, PasswordResetRequest body, HttpContext context, AuthService auth, CancellationToken cancellationToken)
    {
        if (ReadIdentityVerification(body.IdentityVerificationMethod) is not { } method)
        {
            return InvalidIdentityVerification();
        }

        if (!LoginId.TryParse(userId, out var target))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["userId"] = ["利用者IDの形式が正しくありません。"] });
        }

        var admin = SessionClaims.Read(context.User)!.Value.User;
        var reset = await auth.ResetPasswordAsync(admin, target, method, context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        return Refusal(reset.Outcome)
            // 仮の値は、本人の2つ目の要素と合わせたときだけ、新しいパスワードを決めるためのセッションになる（authentication.md 7.4節）。
            ?? Results.Ok(new { resetCode = reset.Value.Code, expiresAt = reset.Value.ExpiresAt });
    }

    /// <summary>
    /// 管理者のロック解除（authentication.md 12.6節）。本文なし、成功は 204（ロックされていなくても 204）。対象が見えなければ 404。
    /// 解いた利用者の、30日以内に成功した接続元を L2 のなじみの接続元の記憶に入れ直す（再起動の後などで記憶が欠けていても、
    /// なじみの端末から L2 に止められずに入れるように）。メモリ上の L1・L2 の枠は空にしない。
    /// </summary>
    private static async Task<IResult> UnlockAsync(string userId, HttpContext context, AuthService auth, FamiliarSources familiar, CancellationToken cancellationToken)
    {
        if (!LoginId.TryParse(userId, out var target))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["userId"] = ["利用者IDの形式が正しくありません。"] });
        }

        var current = SessionClaims.Read(context.User)!.Value;
        var result = await auth.UnlockAsync(current.User, target, context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        if (Refusal(result.Outcome) is { } refusal)
        {
            return refusal;
        }

        var key = LoginKey.Of(Zero.Modules.Tenancy.TenantCode.Parse(current.TenantCode), target);
        foreach (var (source, lastSuccessAt) in result.Value)
        {
            familiar.Remember(key, source, lastSuccessAt);
        }

        return Results.NoContent();
    }

    /// <summary>管理者の資格情報の操作を断るときの応答（staff-administration.md 6.4）。断らないなら null。</summary>
    private static IResult? Refusal(AdminCredentialOutcome outcome) => outcome switch
    {
        AdminCredentialOutcome.Done => null,
        AdminCredentialOutcome.NotFound => NotFoundResults.NotFound(),
        // 同じ管理者が、同じ利用者のパスワードの再設定と2つ目の要素の登録の両方を行おうとした（なりすましの防止）。
        AdminCredentialOutcome.NeedsAnotherAdmin => StaffProblems.NeedsAnotherAdmin(
            "この利用者の2つ目の要素（またはパスワード）を、あなたが登録（再設定）したばかりです。もう一方は別の管理者が行ってください。"),
        AdminCredentialOutcome.NotAllowed => StaffProblems.NotAllowed(),
        AdminCredentialOutcome.SelfTarget => StaffProblems.SelfTarget(
            "自分の資格情報はここでは変えられません。パスワードは自分のパスワードの変更で変え、2つ目の要素は別の管理者に頼んでください。"),
        AdminCredentialOutcome.UserDisabled => StaffProblems.UserDisabled(),
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
    };

    private static async Task<IResult> EnrolSecondFactorAsync(string userId, SecondFactorEnrolRequest body, HttpContext context, AuthService auth, CancellationToken cancellationToken)
    {
        if (ReadIdentityVerification(body.IdentityVerificationMethod) is not { } method)
        {
            return InvalidIdentityVerification();
        }

        if (!LoginId.TryParse(userId, out var target))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["userId"] = ["利用者IDの形式が正しくありません。"] });
        }

        var current = SessionClaims.Read(context.User)!.Value;
        var result = await auth.EnrolSecondFactorAsync(current.User, target, method, context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        if (Refusal(result.Outcome) is { } refusal)
        {
            return refusal;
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
        return Refusal(await auth.RemoveSecondFactorAsync(admin, target, context.Connection.RemoteIpAddress?.ToString(), cancellationToken)) ?? Results.NoContent();
    }

    /// <summary>
    /// Cookie を消し、匿名の利用者に結びついた偽造リクエスト対策のトークンを渡し直す（次のログインで使う）。
    /// 同じ要求の中で後からログインするとき（ロックの解除・利用者の入れ替え）は、<paramref name="issueRequestToken"/> を false にして、
    /// トークンをここで作らない（1つの要求で作れる要求用トークンは1つだけ。#234）。
    /// </summary>
    private static async Task SignOutAsync(HttpContext context, bool issueRequestToken = true)
    {
        await context.SignOutAsync(SessionClaims.Scheme);
        context.User = new ClaimsPrincipal(new ClaimsIdentity());
        if (issueRequestToken)
        {
            IssueRequestToken(context);
        }
    }
}
