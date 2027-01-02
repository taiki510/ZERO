using System.Security.Claims;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Access;

/// <summary>
/// Cookie の認証情報に入れる値（docs/specs/authentication.md 3.2節）。Cookie は ASP.NET Core のデータ保護で暗号化と改ざん検知がされる。
/// Cookie に入れるのは、医療機関ID・セッションID・利用者の内部ID・医療機関コードだけ。状態（ロック中など）と権限は Cookie に入れず、
/// 要求のたびにサーバーのセッションから決めて足す（Cookie を持ち出しても、ロック・失効はサーバーが決める）。
/// </summary>
internal static class SessionClaims
{
    public const string Scheme = "zero-session";

    public const string Tenant = "zero:tenant";
    public const string Session = ClaimTypes.NameIdentifier; // 偽造リクエスト対策のトークンをセッションに結びつける
    public const string User = "zero:user";
    public const string TenantCode = "zero:tenant_code";

    // 要求ごとに足す（Cookie には入らない）
    public const string State = "zero:state";
    public const string LoginId = "zero:login_id";
    public const string DisplayName = "zero:display_name";
    public const string Role = "zero:role";
    public const string Staff = "zero:staff";
    public const string IdleSeconds = "zero:idle_seconds";

    /// <summary>戻した環境の段（<see cref="EnvironmentNotice.ReviewingPhase"/>・<see cref="EnvironmentNotice.OpenPhase"/>）。始めからの環境では付けない。</summary>
    public const string EnvironmentPhase = "zero:environment_phase";
    public const string EnvironmentRestoredTo = "zero:environment_restored_to";

    public const string ActiveState = "active";
    public const string LockedState = "locked";
    public const string PasswordChangeState = "password_change";

    public static ClaimsPrincipal ForCookie(TenantId tenant, string tenantCode, Guid session, UserId user) =>
        new(new ClaimsIdentity(
            [
                new Claim(Tenant, tenant.Value.ToString()),
                new Claim(Session, session.ToString()),
                new Claim(User, user.Value.ToString()),
                new Claim(TenantCode, tenantCode),
            ],
            Scheme));

    /// <summary>Cookie の値を読む。形が崩れていれば null（認証していないものとして扱う）。</summary>
    public static (TenantId Tenant, Guid Session, UserId User, string TenantCode)? Read(ClaimsPrincipal principal)
    {
        if (principal.Identity?.IsAuthenticated != true
            || !TenantId.TryParse(principal.FindFirstValue(Tenant), out var tenant)
            || !Guid.TryParse(principal.FindFirstValue(Session), out var session) || session == Guid.Empty
            || !UserId.TryParse(principal.FindFirstValue(User), out var user)
            || principal.FindFirstValue(TenantCode) is not { Length: > 0 } tenantCode)
        {
            return null;
        }

        return (tenant, session, user, tenantCode);
    }

    /// <summary>要求ごとに足した職種（業務画面に進めるセッションのときだけ）。</summary>
    public static IReadOnlySet<StaffRole> Roles(ClaimsPrincipal principal) =>
        principal.HasClaim(State, ActiveState) ? StaffRoles.FromStored(principal.FindAll(Role).Select(c => c.Value)) : new HashSet<StaffRole>();

    /// <summary>戻した環境のこと（<see cref="EnvironmentNotice"/>）。始めからの環境なら null。</summary>
    public static EnvironmentNotice? Environment(ClaimsPrincipal principal) =>
        principal.FindFirstValue(EnvironmentPhase) is not { } phase ? null : new EnvironmentNotice(
            phase == EnvironmentNotice.ReviewingPhase,
            principal.FindFirstValue(EnvironmentRestoredTo) is { } at ? DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind) : null);

    public static string StateName(SessionState state) => state switch
    {
        SessionState.Active => ActiveState,
        SessionState.Locked => LockedState,
        _ => PasswordChangeState,
    };
}
