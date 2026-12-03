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

    public static IServiceCollection AddAccessModule(this IServiceCollection services)
    {
        // 権限の設定の定義が、医師だけの操作に触れず、表の「△」の外に広げないこと（tenant-settings.md 6.1、T-F3）。違えば起動しない。
        PermissionSettings.EnsureSafe(PermissionSettings.All);

        services.AddTenantScopedDbContext<AccessDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<AuthService>();
        services.AddLoginProtection(); // ログインの入口の守り（#146、authentication.md 12節）
        services.AddScoped<StaffService>();
        services.AddScoped<IStaffDirectory, StaffDirectory>();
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
        PermissionSettingEndpoints.Map(api);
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
        var secret = OneTimeCode.NewSecret();
        await AccessOperator.CreateUserAsync(ownerConnectionString, tenant, id, displayName, password, [StaffRole.Admin], secret, requireNoUsers: true, TimeProvider.System, cancellationToken);
        return new InitialAdmin(OneTimeCode.ToBase32(secret), OneTimeCode.OtpAuthUri(secret, tenantCode.Value, id));
    }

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

        await using (var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended('access.user_account:' || @tenant, 0))", (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction))
        {
            command.Parameters.AddWithValue("tenant", tenant.Value.ToString());
            await command.ExecuteScalarAsync(cancellationToken);
        }

        if (requireNoUsers && await db.Users.AnyAsync(cancellationToken))
        {
            throw new InvalidOperationException("この医療機関には、すでに利用者がいます。初期の管理者は一度だけ作れます。");
        }

        var now = clock.GetUtcNow();
        var user = new UserAccount
        {
            Id = UserId.New(), LoginId = loginId, DisplayName = name, PasswordHash = PasswordPolicy.Hash(password),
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

        await unitOfWork.CommitAsync(cancellationToken);
        return (user.Id, staff.Id);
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
