using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;
using Zero.Modules.Tenancy;

namespace Zero.Modules.Access;

/// <summary>
/// 利用者と認証のモジュール（docs/specs/m2-modules.md 2節、docs/specs/authentication.md）。
/// 職員・職種・操作ごとの権限（#84・#85）も、後からこのモジュールに足す。
/// </summary>
public static class AccessModule
{
    /// <summary>このモジュールが所有するDBスキーマ。</summary>
    public const string Schema = "access";

    /// <summary>
    /// 管理者の職種を持つことを画面に知らせる権限の名前（セッションの応答の permissions）。画面の出し分けの補助で、
    /// サーバーの認可は操作ごと（<see cref="Operation"/>）に行う。
    /// </summary>
    public const string AdminPermission = "access.admin";

    /// <summary>
    /// 認証なしで応答してよいエンドポイント（NFR-001 の3）。患者情報を含まないものだけ。ここにないエンドポイントは、
    /// 業務画面に進めるセッションがなければ 401 になる（認可の既定の方針）。足すときは、この一覧と試験の一覧の両方を変える。
    /// </summary>
    public static readonly IReadOnlyList<string> AnonymousEndpoints =
    [
        "GET /healthz", // 死活確認
        "GET /api/system/status", // システム全体の稼働状態（医療機関で分けない）
        "GET /api/auth/session", // 未ログインには 401 を返すだけ。偽造リクエスト対策のトークンを渡す
        "POST /api/auth/login", // ログインの入口
        "POST /api/auth/logout", // 未ログインなら何もしない
        "* /api/{**path}", // 存在しないAPIに 404 を返すだけ
        "GET {*path:nonfile}", // 画面（静的ファイル）の受け皿
        "HEAD {*path:nonfile}",
    ];

    /// <summary>
    /// 追記だけの表（zero_app に SELECT・INSERT だけを与える。起動時の確かめ <c>DatabaseRoleGuard</c> の7で、UPDATE・DELETE・TRUNCATE・TRIGGER を
    /// 持っていないことを確かめる）。医療機関の届け出た情報の版（#910、docs/specs/prescription-slips.md 5.1・5.7）。
    /// 関門のファイル（DatabasePrivilegeRules）で性格「確定版」とした access の表は、すべてここに載せる（Issue910FacilityProfileDatabaseTests が確かめる）。
    /// </summary>
    public static readonly IReadOnlyList<string> AppendOnlyTables = 
    [
        "access.facility_profile_version", "access.user_usage_change",
        // 職種・申請・決定・兼務の履歴（#84 の実装B、staff-administration.md 5.3〜5.6）
        "access.staff_role_change", "access.staff_change_request", "access.staff_change_decision", "access.approval_policy_change",
        "access.second_factor_change", // 2つ目の要素の登録・再登録・解除（#84 の実装C、同 5.8）
        "access.user_notice_ack", // 本人が知らせを確かめた記録（#84 の実装E、同 5.8）
        "access.permission_setting_change", "access.auth_setting_change", "access.security_review", // 設定の変更の履歴と、確かめた記録（#84 の実装F、同 5.9・11章）
        "access.operator_account_action", // 運用者がアカウントに行ったこと（#84 の実装D、同 5.10。zero_app は SELECT だけで、INSERT も持たない）
        "access.recovery_opening", "access.recovery_reviewer", // 戻した環境の、職員を入れる門を開けた記録と見直し役（#1643、db-backup-restore.md 6.2。zero_app は SELECT だけ）
    ];

    public static IServiceCollection AddAccessModule(this IServiceCollection services)
    {
        // 権限の設定の定義が、医師だけの操作に触れず、表の「△」の外に広げないこと（tenant-settings.md 6.1、T-F3）。違えば起動しない。
        PermissionSettings.EnsureSafe(PermissionSettings.All);
        OperationWording.EnsureComplete(); // すべての操作に、一覧と CSV に出す言葉があること（staff-administration.md 10.2・10.3）

        services.AddTenantScopedDbContext<AccessDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<AuthService>();
        services.AddLoginProtection(); // ログインの入口の守り（#146、authentication.md 12節）
        services.AddScoped<AdminOperationGuard>(); // 職員・資格情報の操作のロックの順と、操作した人の読み直し（#84、staff-administration.md 7.1）
        services.AddScoped<StaffService>();
        services.AddScoped<StaffRegistrationService>(); // 職員の登録（#84 の実装C）
        services.AddScoped<StaffUsageService>();
        services.AddScoped<StaffChangeService>(); // 権限の変更の申請と承認（#84 の実装B）
        services.AddScoped<AuthSettingStore>(); // 認証の設定（#84 の実装F）
        services.AddScoped<SecurityReviewService>(); // 安全設定の差の一覧と、確かめた記録（同）
        services.AddScoped<Zero.Kernel.Settings.ITenantSettingWriter>(sp => sp.GetRequiredService<AuthSettingStore>());
        services.AddScoped<Zero.Kernel.Settings.ITenantSettingListing>(sp => sp.GetRequiredService<AuthSettingStore>());
        services.AddScoped<ApprovalPolicyService>();
        services.AddScoped<StaffListService>(); // 職員・管理者権限の一覧と CSV（#84 の実装E）
        services.AddScoped<UserNoticeService>(); // 本人とほかの管理者への知らせ（同上）
        services.AddScoped<IStaffDirectory, StaffDirectory>();
        services.AddScoped<IFacilityProfileDirectory, FacilityProfileDirectory>(); // #910（prescription-slips.md 4.2）
        services.AddScoped<IAuthorizationDenialLog, AuthorizationDenialLog>();
        services.AddScoped<IAuthorizationHandler, OperationAuthorizationHandler>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, OperationDenialRecorder>();
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, CurrentUser>();

        services.AddAuthentication(SessionClaims.Scheme)
            .AddCookie(SessionClaims.Scheme, options =>
            {
                options.Cookie.Name = "zero-session";
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.ExpireTimeSpan = AuthPolicy.AbsoluteSessionLifetime;
                options.SlidingExpiration = false; // 無操作の期限はサーバーのセッションが持つ（web-shell.md 3節の必須事項3）
                options.Events.OnRedirectToLogin = context => Status(context.Response, StatusCodes.Status401Unauthorized);
                options.Events.OnRedirectToAccessDenied = context => Status(context.Response, StatusCodes.Status403Forbidden);
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(AuthEndpoints.SessionPolicy, policy => policy.RequireAuthenticatedUser().RequireClaim(SessionClaims.State))
            .AddPolicy(AuthEndpoints.PasswordChangePolicy, policy => policy.RequireAuthenticatedUser()
                .RequireClaim(SessionClaims.State, SessionClaims.ActiveState, SessionClaims.PasswordChangeState))
            .AddPolicy(AuthEndpoints.WorkspacePolicy, policy => Workspace(policy))
            // 利用者の資格情報の管理（再設定・2つ目の要素）は、操作 user.credentials.update（管理者の職種だけ）として認可する（#85）。
            .AddPolicy(AuthEndpoints.AdminPolicy, OperationAuthorization.PolicyFor(Operation.UserCredentialsUpdate))
            // 監査のモジュールは Access を参照しないので、方針の名前だけを決め、操作の認可はここで当てる（#86。拒否は記録に残る）。
            .AddPolicy(AuditModule.ReadPolicy, OperationAuthorization.PolicyFor(Operation.AuditRead))
            .AddPolicy(AuditModule.VerifyPolicy, OperationAuthorization.PolicyFor(Operation.AuditVerify))
            // 目印（AllowAnonymous・RequireAuthorization）のないエンドポイントは、業務画面に進めるセッションを求める（NFR-001 の1、NFR-012 の1）。
            .SetFallbackPolicy(Workspace(new AuthorizationPolicyBuilder()).Build());

        services.AddAntiforgery(options =>
        {
            options.HeaderName = AuthEndpoints.RequestTokenHeader;
            options.Cookie.Name = "zero-xsrf";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.SuppressXFrameOptionsHeader = true; // すべての応答に DENY を付けている（SecurityHeaders）
        });
        return services;
    }

    private static AuthorizationPolicyBuilder Workspace(AuthorizationPolicyBuilder policy) =>
        policy.RequireAuthenticatedUser().RequireClaim(SessionClaims.State, SessionClaims.ActiveState);

    private static Task Status(HttpResponse response, int status)
    {
        response.StatusCode = status;
        return Task.CompletedTask;
    }

    /// <summary>認証・セッションの確認・認可を組み込む。UseRouting の後、エンドポイントの前に呼ぶ。</summary>
    public static IApplicationBuilder UseAccess(this IApplicationBuilder app)
    {
        app.UseAuthentication();
        app.Use(AccessMiddleware.InvokeAsync);
        app.UseAuthorization();
        return app;
    }

    /// <summary>
    /// まとまり（/api）のすべてのエンドポイントで、GET・HEAD・OPTIONS 以外の要求に偽造リクエスト対策のトークンを求める（ADR-0005）。
    /// エンドポイントごとに付けると付け忘れても気づけないので、既定で付ける（authentication.md 7節の冒頭）。
    /// 認可の後（エンドポイントの手前）で確かめるので、認証していない要求は先に 401 になる。
    /// </summary>
    public static RouteGroupBuilder RequireAntiforgeryForWrites(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.AddEndpointFilter(AuthEndpoints.ValidateAntiforgeryForWrites);
        return group;
    }

    public static IEndpointRouteBuilder MapAccessEndpoints(this IEndpointRouteBuilder api)
    {
        AuthEndpoints.Map(api);
        StaffEndpoints.Map(api);
        StaffListEndpoints.Map(api);
        UserNoticeEndpoints.Map(api);
        StaffChangeEndpoints.Map(api);
        PermissionSettingEndpoints.Map(api);
        SecurityReviewEndpoints.Map(api);
        FacilityProfileEndpoints.Map(api); // #910（prescription-slips.md 8.2）
        return api;
    }

    /// <summary>このモジュールのDBスキーマを最新にする。移行用の接続（zero_owner）で動く。</summary>
    public static async Task MigrateAsync(string migrationConnectionString, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(migrationConnectionString);
        var options = new DbContextOptionsBuilder<AccessDbContext>();
        AccessDbContext.Configure(options, migrationConnectionString);
        await using var db = new AccessDbContext(options.Options);
        await db.Database.MigrateAsync(cancellationToken);
    }

    /// <summary>初期の管理者を作った結果。2つ目の要素の秘密の鍵は、運用者が管理者本人の認証アプリに登録するために一度だけ表示する。</summary>
    public sealed record InitialAdmin(string SecondFactorSecret, string OtpAuthUri);

    /// <summary>
    /// 運用者のコマンド：医療機関の最初の管理者を作る（NFR-060 の1。docs/specs/authentication.md 7.6節）。HTTP のAPIにしない。
    /// 所有者の接続（ConnectionStrings:ZeroMigration）で動く。その医療機関に利用者が1人でもいれば
    /// <see cref="InvalidOperationException"/>（一度だけ。同時に呼ばれても1人だけ）。パスワードは条件（NFR-003）を満たさなければ
    /// <see cref="ArgumentException"/>。パスワードは結果にもログにも出さない。
    /// </summary>
    public static async Task<InitialAdmin> CreateInitialAdminAsync(
        string ownerConnectionString, TenantId tenant, TenantCode tenantCode, string loginId, string displayName, string password,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tenantCode);
        var id = LoginId.TryParse(loginId, out var parsed) ? parsed : throw new ArgumentException("利用者IDの形式が正しくありません（半角の英小文字・数字・点・下線・ハイフンで3〜64文字）。", nameof(loginId));
        if (id.SuggestsSharing)
        {
            throw new ArgumentException(LoginId.SharingError, nameof(loginId));
        }

        var secret = OneTimeCode.NewSecret();
        await AccessOperator.CreateUserAsync(ownerConnectionString, tenant, id, displayName, password, [StaffRole.Admin], secret, requireNoUsers: true, TimeProvider.System, cancellationToken);
        return new InitialAdmin(OneTimeCode.ToBase32(secret), OneTimeCode.OtpAuthUri(secret, tenantCode.Value, id));
    }

    /// <summary>取り込んだ管理者を戻した結果。鍵は一度だけ表示する。連鎖の番号と日時は、運用の記録との突き合わせに出す（tenant-export.md 6.3.2節）。</summary>
    public sealed record ReissuedAdmin(string OtpAuthUri, long AuditChainSequence, DateTimeOffset AuditOccurredAt);

    /// <summary>
    /// 運用者のコマンド：取り込んだ管理者を1人ずつ戻す（docs/specs/tenant-export.md 6.3.2節、ADR-0028 の決定5）。HTTP のAPIにしない。
    /// 所有者の接続で動き、利用者の作成と同じ勧告ロックを取った1つのトランザクションの中で、指定した利用者が再発行を待つ状態で、
    /// 利用停止・無効でなく、結びつく職員がいま管理者の職種を持つことを確かめる（取り込んだ管理者ごとに最大1回。通常の医療機関では一度も成功しない）。
    /// 反していれば何も変えずに <see cref="InvalidOperationException"/>、パスワードが条件（NFR-003）を満たさなければ <see cref="ArgumentException"/>。
    /// 失敗の文に、ほかの利用者の利用者IDも患者の情報も出さない。パスワードは結果にもログにも出さない。
    /// </summary>
    public static Task<ReissuedAdmin> ReissueImportedAdminAsync(
        string ownerConnectionString, TenantId tenant, TenantCode tenantCode, string loginId, string password, CancellationToken cancellationToken = default) =>
        AccessOperator.ReissueImportedAdminAsync(ownerConnectionString, tenant, tenantCode, loginId, password, TimeProvider.System, cancellationToken);

    /// <summary>
    /// 取り込める職種の変更の番号の上限（#384）。2^53−1（JavaScript の Number で正確に表せる最大の整数）。
    /// 取り込みは職種の変更の番号を取り込み先の連番で振り直し、書き出しの番号は並びの順にだけ使う（tenant-export.md 3.1節）。
    /// そのため、この上限は取り込み先の連番を守るためのものではなく、ありえないほど大きな番号を入力の誤りとして拒むためのもの。
    /// 取り込みが連番を進めるのは入れた行の数だけなので、通常の書き込みで振られる番号がこの上限に届くことはなく、正しい書き出しを拒むことはない。
    /// </summary>
    internal const long MaxImportedRoleChangeId = 9_007_199_254_740_991;

    /// <summary>
    /// 開発・試験の構成でだけ使う：架空の利用者を、呼び出し側が決めた2つ目の要素の鍵で作る（作業コピーごとのアプリの起動、#164）。
    /// 本番の構成で呼ばせない確かめ（環境名と、開発用DBの資格情報であること）は、呼び出し側の運用者のコマンド
    /// （Zero.Api の DevelopmentSeed）が、DBに触れる前に行う。所有者の接続（ConnectionStrings:ZeroMigration）で動く。
    /// 同じ利用者IDがあれば <see cref="InvalidOperationException"/>。パスワードの条件（NFR-003）は本番と同じに確かめる。
    /// internal にして Zero.Api にだけ見せる（InternalsVisibleTo）：ほかのモジュールや外からは呼べない（#180）。
    /// </summary>
    internal static async Task CreateDevelopmentUserAsync(
        string ownerConnectionString, TenantId tenant, string loginId, string displayName, string password, IReadOnlyCollection<StaffRole> roles,
        byte[] secondFactorSecret, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(secondFactorSecret);
        if (secondFactorSecret.Length != OneTimeCode.SecretLength)
        {
            throw new ArgumentException($"2つ目の要素の鍵は {OneTimeCode.SecretLength} バイトにしてください。", nameof(secondFactorSecret));
        }

        var id = LoginId.TryParse(loginId, out var parsed) ? parsed : throw new ArgumentException("利用者IDの形式が正しくありません。", nameof(loginId));
        await AccessOperator.CreateUserAsync(ownerConnectionString, tenant, id, displayName, password, roles, secondFactorSecret, requireNoUsers: false, TimeProvider.System, cancellationToken);
    }

    /// <summary>
    /// 開発・試験の構成でだけ使う：その医療機関にすでにある利用者IDを返す（開発用データの投入が、足りない分だけ入れるため。#180）。
    /// 所有者の接続で動く。internal（Zero.Api にだけ見せる）。
    /// </summary>
    internal static async Task<IReadOnlySet<string>> ListLoginIdsAsync(string ownerConnectionString, TenantId tenant, CancellationToken cancellationToken = default)
    {
        await using var services = AccessOperator.OwnerServices(ownerConnectionString);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(cancellationToken);
        var db = scope.ServiceProvider.GetRequiredService<AccessDbContext>();
        var ids = await db.Users.AsNoTracking().Select(u => u.LoginId).ToListAsync(cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
        return ids.Select(i => i.ToString()).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// 開発・試験の構成でだけ使う：その医療機関の利用者IDごとの職員ID（開発用データの投入が、会計連携の医師の対応を入れるため。#427）。
    /// 所有者の接続で動く。internal（Zero.Api にだけ見せる）。
    /// </summary>
    internal static async Task<IReadOnlyDictionary<string, StaffId>> ListStaffIdsByLoginIdAsync(string ownerConnectionString, TenantId tenant, CancellationToken cancellationToken = default)
    {
        await using var services = AccessOperator.OwnerServices(ownerConnectionString);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(cancellationToken);
        var db = scope.ServiceProvider.GetRequiredService<AccessDbContext>();
        var rows = await db.Staff.AsNoTracking()
            .Join(db.Users.AsNoTracking(), s => s.UserId, u => u.Id, (s, u) => new { u.LoginId, s.Id })
            .ToListAsync(cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
        return rows.ToDictionary(r => r.LoginId.ToString(), r => r.Id, StringComparer.Ordinal);
    }

    /// <summary>
    /// 開発・試験の構成でだけ使う：医療機関の届け出た情報の版がなければ、架空の値で版1を入れる（docs/specs/prescription-slips.md 5.7 の開発の種まき、#910）。
    /// 実在の医療機関の値にならないもの（名称「架空内科クリニック」、医療機関コード「0000000」など）だけを使う。入れたら true。
    /// 所有者の接続で動く。internal（Zero.Api にだけ見せる）。
    /// </summary>
    internal static async Task<bool> SeedDevelopmentFacilityProfileAsync(string ownerConnectionString, TenantId tenant, StaffId admin, CancellationToken cancellationToken = default)
    {
        await using var services = AccessOperator.OwnerServices(ownerConnectionString);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(cancellationToken);
        var db = scope.ServiceProvider.GetRequiredService<AccessDbContext>();
        if (await db.FacilityProfileVersions.AsNoTracking().AnyAsync(cancellationToken))
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return false;
        }

        db.FacilityProfileVersions.Add(new FacilityProfileVersionRecord
        {
            Id = Guid.NewGuid(),
            Version = 1,
            Name = "架空内科クリニック",
            Address = "架空県架空市架空町1-1",
            Phone = "000-0000-0000",
            PrefectureCode = "13",
            InstitutionCode = "0000000",
            RecordedBy = admin,
            RequestId = Guid.NewGuid(),
        });
        await db.SaveChangesAsync(cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// 開発・試験の構成でだけ使う：利用者IDから、利用者IDと職員IDを引く（架空患者データの生成器が、登録した職員と監査の操作者を決めるため。#91）。
    /// いなければ null。所有者の接続で動く。internal（Zero.Api にだけ見せる）。
    /// </summary>
    internal static async Task<(UserId User, StaffId Staff)?> FindUserAndStaffByLoginIdAsync(string ownerConnectionString, TenantId tenant, string loginId, CancellationToken cancellationToken = default)
    {
        await using var services = AccessOperator.OwnerServices(ownerConnectionString);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(cancellationToken);
        var db = scope.ServiceProvider.GetRequiredService<AccessDbContext>();
        // 医療機関の絞り込みを、行単位のセキュリティだけに任せず、明示する（#845 のレビュー セキュリティ R2）。
        var rows = await db.Staff.AsNoTracking().Where(s => s.TenantId == tenant)
            .Join(db.Users.AsNoTracking().Where(u => u.TenantId == tenant), s => s.UserId, u => u.Id, (s, u) => new { u.LoginId, UserId = u.Id, StaffId = s.Id })
            .ToListAsync(cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
        var row = rows.FirstOrDefault(r => string.Equals(r.LoginId.ToString(), loginId, StringComparison.Ordinal));
        return row is null ? null : (row.UserId, row.StaffId);
    }
}

/// <summary>
/// 要求の外で、所有者の接続から access の表を扱う処理（運用者のコマンドと、試験の準備）。
/// Kernel の作業の単位と <see cref="ITenantContext"/> をそのまま使い、行単位のセキュリティの下で1つの医療機関だけを扱う
/// （tenant-isolation.md 3.4節。所有者にも FORCE でポリシーが効く）。
/// </summary>
internal static class AccessOperator
{
    /// <summary>
    /// 利用者を、結びつく職員と一緒に作る（NFR-007 の1）。<paramref name="requireNoUsers"/> なら、その医療機関に利用者がいないときだけ作る（初期の管理者）。
    /// 同じ医療機関の同時の作成は、トランザクション限りの勧告ロックで1つずつにする。職種は空でもよい（何もできない利用者。NFR-008 の3）。
    /// </summary>
    public static async Task<UserId> CreateUserAsync(
        string ownerConnectionString, TenantId tenant, LoginId loginId, string displayName, string password, bool isAdmin, byte[]? secondFactorSecret,
        bool requireNoUsers, TimeProvider clock, CancellationToken cancellationToken) =>
        (await CreateUserAsync(ownerConnectionString, tenant, loginId, displayName, password, isAdmin ? [StaffRole.Admin] : [], secondFactorSecret, requireNoUsers, clock, cancellationToken)).User;

    /// <inheritdoc cref="CreateUserAsync(string, TenantId, LoginId, string, string, bool, byte[], bool, TimeProvider, CancellationToken)"/>
    public static async Task<(UserId User, StaffId Staff)> CreateUserAsync(
        string ownerConnectionString, TenantId tenant, LoginId loginId, string displayName, string password, IReadOnlyCollection<StaffRole> roles, byte[]? secondFactorSecret,
        bool requireNoUsers, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(roles);
        var name = displayName?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 100)
        {
            throw new ArgumentException("氏名は1〜100文字で指定してください。", nameof(displayName));
        }

        if (PasswordPolicy.Validate(password, loginId, name) is { } reason)
        {
            throw new ArgumentException(reason, nameof(password));
        }

        await using var services = OwnerServices(ownerConnectionString);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(cancellationToken);
        var db = scope.ServiceProvider.GetRequiredService<AccessDbContext>();

        // 職員を変える操作と同じ勧告ロックを先に取る（staff-administration.md 7.1 の1 → 2 の順）。
        await AdminOperationGuard.LockTenantAsync(unitOfWork, tenant, cancellationToken);
        await AdminOperationGuard.LockNewUsersAsync(unitOfWork, tenant, cancellationToken);

        if (requireNoUsers && await db.Users.AnyAsync(cancellationToken))
        {
            throw new InvalidOperationException("この医療機関には、すでに利用者がいます。初期の管理者は一度だけ作れます。");
        }

        // 戻した環境で作った・取り込んだ医療機関の最初の管理者は、見直し役にもなる（db-backup-restore.md 6.2）。環境の記録がないまま門が閉じているなら断る。
        var userId = UserId.New();
        var door = requireNoUsers ? await StaffDoor.RequireRecoveryOrOpenAsync(unitOfWork, tenant, userId, cancellationToken) : null;

        var now = clock.GetUtcNow();
        var user = new UserAccount
        {
            Id = userId, LoginId = loginId, DisplayName = name, PasswordHash = PasswordPolicy.Hash(password),
            SecondFactorSecret = secondFactorSecret, CreatedAt = now,
        };
        db.Users.Add(user);
        var staff = new StaffRecord { Id = StaffId.New(), UserId = user.Id, Roles = StaffRoles.ToStored(roles), CreatedAt = now };
        db.Staff.Add(staff); // 外部キーの向きに沿って、EF が利用者の行を先に入れる
        if (requireNoUsers)
        {
            db.Events.Add(new AuthEvent { Id = Guid.CreateVersion7(), OccurredAt = now, Action = "initial_admin.created", SubjectUserId = user.Id });
            scope.ServiceProvider.GetRequiredService<IAuditRecorder>().Record(
                new AuditEvent(AuditAction.InitialAdminCreated, AuditOutcome.Succeeded) { Target = AuditTarget.OfUser(user.Id) });
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new InvalidOperationException($"利用者ID {loginId} はこの医療機関ですでに使われています。", ex);
        }

        if (door is not null)
        {
            await door.RecordReviewerAsync(unitOfWork, tenant, user.Id, cancellationToken);
        }

        await unitOfWork.CommitAsync(cancellationToken);
        return (user.Id, staff.Id);
    }

    /// <inheritdoc cref="AccessModule.ReissueImportedAdminAsync"/>
    public static async Task<AccessModule.ReissuedAdmin> ReissueImportedAdminAsync(
        string ownerConnectionString, TenantId tenant, TenantCode tenantCode, string loginId, string password, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenantCode);
        const string NotEligible = "指定した利用者は、再発行を待つ取り込んだ管理者ではありません（取り込んだ管理者ごとに一度だけ戻せます）。";
        var id = LoginId.TryParse(loginId, out var parsed) ? parsed : throw new InvalidOperationException(NotEligible);

        await using var services = OwnerServices(ownerConnectionString);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(cancellationToken);
        var db = scope.ServiceProvider.GetRequiredService<AccessDbContext>();

        // 利用者の作成と同じ勧告ロック（同時に呼ばれても1人だけ。6.3.2節）。条件はロックの後に読んだ値で確かめる。
        // 職員を変える操作と同じ勧告ロックを先に取る（staff-administration.md 7.1 の1 → 2 の順）。
        await AdminOperationGuard.LockTenantAsync(unitOfWork, tenant, cancellationToken);
        await AdminOperationGuard.LockNewUsersAsync(unitOfWork, tenant, cancellationToken);

        var user = await db.Users.SingleOrDefaultAsync(u => u.LoginId == id, cancellationToken);
        var admin = StaffRoles.Name(StaffRole.Admin);
        if (user is null || user.CredentialStatus != CredentialStatuses.AwaitingReissue || user.UsageStatus != UsageStatuses.Active
            || !await db.Staff.AsNoTracking().AnyAsync(s => s.UserId == user.Id && s.Roles.Contains(admin), cancellationToken))
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw new InvalidOperationException(NotEligible);
        }

        if (PasswordPolicy.Validate(password, user.LoginId, user.DisplayName) is { } reason)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw new ArgumentException(reason, nameof(password));
        }

        var door = await StaffDoor.RequireRecoveryOrOpenAsync(unitOfWork, tenant, user.Id, cancellationToken); // --create-initial-admin と同じ（見直し役にもなる）

        // 再発行の途中（仮のパスワード・鍵）があれば置き換える。鍵は運用者が登録したことを表して登録者を空にする（--create-initial-admin と同じ）。
        var secret = OneTimeCode.NewSecret();
        var now = clock.GetUtcNow();
        user.PasswordHash = PasswordPolicy.Hash(password);
        user.MustChangePassword = false;
        user.TemporaryUntil = null;
        user.TemporaryIssuedBy = null;
        user.SecondFactorSecret = secret;
        user.SecondFactorEnrolledBy = null;
        user.SecondFactorLastStep = null;
        user.CredentialStatus = CredentialStatuses.Active;
        user.CredentialRevision++;
        db.Events.Add(new AuthEvent { Id = Guid.CreateVersion7(), OccurredAt = now, Action = AuthEvent.ImportedAdminReissued, SubjectUserId = user.Id });
        scope.ServiceProvider.GetRequiredService<IAuditRecorder>().Record(
            new AuditEvent(AuditAction.ImportedAdminReissued, AuditOutcome.Succeeded) { Target = AuditTarget.OfUser(user.Id) });
        await db.SaveChangesAsync(cancellationToken);
        await door.RecordReviewerAsync(unitOfWork, tenant, user.Id, cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);

        // 残した監査の記録の連鎖の番号と日時（秘密ではない。運用の記録との突き合わせに出す。6.3.2節）。
        await unitOfWork.BeginAsync(cancellationToken);
        long sequence;
        DateTimeOffset occurredAt;
        await using (var command = new NpgsqlCommand(
            "SELECT chain_seq, occurred_at FROM audit.audit_entry WHERE tenant_id = @tenant AND action = @action AND target_id = @user ORDER BY chain_seq DESC LIMIT 1",
            (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction))
        {
            command.Parameters.AddWithValue("tenant", tenant.Value);
            command.Parameters.AddWithValue("action", AuditAction.ImportedAdminReissued.Code);
            command.Parameters.AddWithValue("user", user.Id.Value);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                throw new InvalidOperationException("戻した記録が監査の連鎖に見つかりません。");
            }

            sequence = reader.GetInt64(0);
            occurredAt = new DateTimeOffset(reader.GetFieldValue<DateTime>(1), TimeSpan.Zero);
        }

        await unitOfWork.RollbackAsync(cancellationToken);
        return new AccessModule.ReissuedAdmin(OneTimeCode.OtpAuthUri(secret, tenantCode.Value, user.LoginId), sequence, occurredAt);
    }

    /// <summary>所有者の接続で Kernel と access の DbContext だけを組み立てる。</summary>
    internal static ServiceProvider OwnerServices(string ownerConnectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Zero"] = ownerConnectionString })
            .Build();
        var services = new ServiceCollection();
        services.AddZeroKernel(configuration);
        services.AddTenantScopedDbContext<AccessDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", AccessModule.Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.AddAuditModule(); // 運用者のコマンドの出来事も監査ログに残す（操作した者は system）
        services.AddLogging();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }
}
