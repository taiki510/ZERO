using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;

namespace Zero.Modules.Access;

/// <summary>
/// 認証の後、認可の前に動く（docs/specs/authentication.md 3.3節、tenant-isolation.md 3.1節の2）。
/// <list type="number">
/// <item>Cookie が指すサーバーのセッションを確かめる。終了・失効・医療機関の無効なら、認証していない要求として扱い、Cookie を消す。</item>
/// <item>画面が表示している利用者の申告（<see cref="ScreenUserClaim"/>）を、セッションの利用者と照らす。違えば、認可・本文の読み取り・業務の処理に
/// 進まずに断る。対象は AllowAnonymous の目印のないすべての口（session-user-match.md 3.2節。口ごとに付けないので、付け忘れない）。</item>
/// <item>セッションの状態（業務画面に進める・ロック中・新しいパスワードが要る）と、いまの職種を認証情報に足す。認可はこれで決める
/// （職種は要求ごとに DB から読むので、変更は次の要求から効く。REQ-701 の3）。</item>
/// <item>戻した環境の見直しの間（門が閉じていて、見直し役として入っている）は、目印（<see cref="AllowedWhileReviewingMetadata"/>）のない口を 403 で断る
/// （docs/specs/db-backup-restore.md 6.2）。対象は AllowAnonymous の目印のないすべての口。</item>
/// <item>業務のAPIの要求（無操作の時刻を進めない目印のないもの）なら、無操作の時刻を進める。</item>
/// <item>ログインの入口以外では、いまの医療機関（<see cref="ITenantContext"/>）を Cookie の医療機関に設定する。</item>
/// </list>
/// セッションの確認は、要求の範囲とは別の範囲（作業の単位）で行い、終えてから要求の処理に進む（要求が接続を2本同時に持たない）。
/// </summary>
internal static class AccessMiddleware
{
    public static async Task InvokeAsync(HttpContext context, Func<Task> next)
    {
        if (SessionClaims.Read(context.User) is { } cookie)
        {
            var endpoint = context.GetEndpoint();
            // 業務のAPI（認証が要るもの）の要求だけを操作と数える。認証なしで応答するもの（システムの稼働状態・セッションの確認など）は
            // 業務の操作ではないので、目印がなくても進めない（authentication.md 3.3節の3）。
            var anonymous = endpoint?.Metadata.GetMetadata<IAllowAnonymous>() is not null;
            var touch = endpoint is not null
                        && context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
                        && endpoint.Metadata.GetMetadata<DoesNotExtendSessionMetadata>() is null
                        && !anonymous;
            var screenUser = anonymous ? null : ScreenUserClaim.Read(context.Request, cookie.TenantCode);

            ValidatedSession? validated;
            await using (var scope = context.RequestServices.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope())
            {
                validated = await scope.ServiceProvider.GetRequiredService<AuthService>()
                    .ValidateAsync(cookie.Tenant, cookie.Session, cookie.User, touch, screenUser, context.Connection.RemoteIpAddress?.ToString(), context.RequestAborted);
            }

            if (validated is null)
            {
                await context.SignOutAsync(SessionClaims.Scheme);
                context.User = new ClaimsPrincipal(new ClaimsIdentity());
            }
            else if (screenUser?.Check(validated.LoginId) is { } check and not ScreenUserCheck.Matched)
            {
                // 状態（ロック中など）より先に答える。後の利用者がロック中でも、前の利用者の画面には「利用者が替わった」と伝える。
                await ScreenUserClaim.Refuse(context, check, cookie.User).ExecuteAsync(context);
                return;
            }
            else if (validated.Environment is { Reviewing: true } && endpoint is not null && !anonymous && endpoint.Metadata.GetMetadata<AllowedWhileReviewingMetadata>() is null)
            {
                await StaffDoorEndpoints.NotOpen().ExecuteAsync(context);
                return;
            }
            else
            {
                context.User = WithState(context.User, validated);
                if (endpoint?.Metadata.GetMetadata<LoginEntranceMetadata>() is null)
                {
                    await context.RequestServices.GetRequiredService<ITenantContext>().SetAsync(cookie.Tenant, context.RequestAborted);
                }
            }
        }
        else if (context.User.Identity?.IsAuthenticated == true)
        {
            // 形の崩れた認証情報は、認証していないものとして扱う。
            await context.SignOutAsync(SessionClaims.Scheme);
            context.User = new ClaimsPrincipal(new ClaimsIdentity());
        }

        await next();
    }

    /// <summary>Cookie の値に、サーバーのセッションから決めた状態を足した認証情報。</summary>
    public static ClaimsPrincipal WithState(ClaimsPrincipal cookie, ValidatedSession session)
    {
        var identity = new ClaimsIdentity(cookie.Claims.Where(c => c.Type is SessionClaims.Tenant or SessionClaims.Session or SessionClaims.User or SessionClaims.TenantCode), SessionClaims.Scheme);
        identity.AddClaim(new Claim(SessionClaims.State, SessionClaims.StateName(session.State)));
        identity.AddClaim(new Claim(SessionClaims.LoginId, session.LoginId.Value));
        identity.AddClaim(new Claim(SessionClaims.DisplayName, session.DisplayName));
        identity.AddClaim(new Claim(SessionClaims.IdleSeconds, ((int)session.IdleLockAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture)));
        if (session.Environment is { } environment)
        {
            identity.AddClaim(new Claim(SessionClaims.EnvironmentPhase, environment.Reviewing ? EnvironmentNotice.ReviewingPhase : EnvironmentNotice.OpenPhase));
            if (environment.RestoredTo is { } restoredTo)
            {
                identity.AddClaim(new Claim(SessionClaims.EnvironmentRestoredTo, restoredTo.ToString("O", CultureInfo.InvariantCulture)));
            }
        }

        // 職種は業務画面に進めるセッションにだけ足す（ロック中・新しいパスワードが要る間は、どの操作も行えない）。
        if (session.State == SessionState.Active)
        {
            foreach (var role in StaffRoles.ToStored(session.Roles))
            {
                identity.AddClaim(new Claim(SessionClaims.Role, role));
            }

            if (session.Staff is { } staff)
            {
                identity.AddClaim(new Claim(SessionClaims.Staff, staff.Value.ToString()));
            }
        }

        return new ClaimsPrincipal(identity);
    }
}

/// <summary>いまの利用者（Kernel の口の実装。m2-modules.md 4節）。業務画面に進めるセッションのときだけ値を返す。</summary>
internal sealed class CurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private ClaimsPrincipal? Principal =>
        accessor.HttpContext?.User is { } user && user.HasClaim(SessionClaims.State, SessionClaims.ActiveState) ? user : null;

    public bool IsAuthenticated => Principal is not null;

    public UserId? UserId => Principal is { } p && SessionClaims.Read(p) is { } c ? c.User : null;

    /// <summary>利用者に結びつく職員（#85）。職員がいなければ null。</summary>
    public StaffId? StaffId => Principal is { } p && Zero.Kernel.Identifiers.StaffId.TryParse(p.FindFirstValue(SessionClaims.Staff), out var staff) ? staff : null;

    /// <summary>いまのセッションのID（セッションのクッキーの値から。patient-background.md 12節）。</summary>
    public Guid? SessionId => Principal is { } p && SessionClaims.Read(p) is { } c ? c.Session : null;
}
