using System.Data.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;

namespace Zero.Modules.Access;

/// <summary>
/// エンドポイントが求める操作（認可の要件）。<see cref="Operations"/> のどれか1つが許されていれば通す
/// （ふつうは1つ。「どちらか」は <see cref="OperationAuthorization.RequireAnyOperation{TBuilder}"/>）。
/// </summary>
internal sealed class OperationRequirement(params Operation[] operations) : IAuthorizationRequirement
{
    public IReadOnlyList<Operation> Operations { get; } = operations;

    /// <summary>記録に残す操作の識別子（最初の操作）。</summary>
    public Operation Operation => Operations[0];
}

/// <summary>
/// 操作ごとの認可（ADR-0005、NFR-008 の2、REQ-701）。業務のAPIは、画面の出し分けとは関係なく、要求ごとにここで判断する。
/// 職種は AccessMiddleware が要求ごとに DB から読んで認証情報に足したもの（変更は次の要求から効く）。
/// </summary>
public static class OperationAuthorization
{
    /// <summary>
    /// エンドポイントに操作の権限を求める。業務画面に進めるセッション（ロック中でない）と、その操作が許された職種を求める。
    /// 認証していなければ 401、権限がなければ 403 で、拒んだことを記録に残す（REQ-701 の5）。
    /// </summary>
    public static TBuilder RequireOperation<TBuilder>(this TBuilder builder, Operation operation)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(operation);
        return builder.RequireAuthorization(PolicyFor(operation));
    }

    /// <summary>
    /// エンドポイントに、挙げた操作のどれか1つの権限を求める（docs/specs/patient-background.md 5.4節。アレルギーの薬・その他と食物など、
    /// 職種で見える範囲が分かれる口）。<see cref="RequireOperation{TBuilder}"/> と同じく、拒んだら記録する（記録の操作は最初に挙げたもの）。
    /// 範囲の中の確かめ（どの分類を読める・書けるか）は、口の中で行う。
    /// </summary>
    public static TBuilder RequireAnyOperation<TBuilder>(this TBuilder builder, params Operation[] operations)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(operations);
        if (operations.Length == 0 || operations.Any(o => o is null))
        {
            throw new ArgumentException("操作を1つ以上挙げてください。", nameof(operations));
        }

        return builder.RequireAuthorization(PolicyFor(operations));
    }

    internal static AuthorizationPolicy PolicyFor(params Operation[] operations) =>
        new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireClaim(SessionClaims.State, SessionClaims.ActiveState)
            .AddRequirements(new OperationRequirement(operations))
            .Build();
}

/// <summary>
/// 操作の要件を判断する（<see cref="OperationPolicy"/>）。「△」の欄で設定が要るときだけ、別の範囲（作業の単位）で設定を読む。
/// 設定を読めなければ広げない（tenant-settings.md 4.4）。ログには設定のキーと医療機関IDだけを出す。
/// </summary>
internal sealed partial class OperationAuthorizationHandler(IServiceScopeFactory scopes, ILogger<OperationAuthorizationHandler> logger)
    : AuthorizationHandler<OperationRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, OperationRequirement requirement)
    {
        var roles = SessionClaims.Roles(context.User);
        if (roles.Count == 0 || SessionClaims.Read(context.User) is not { } session)
        {
            return;
        }

        var cancellationToken = (context.Resource as HttpContext)?.RequestAborted ?? CancellationToken.None;
        foreach (var operation in requirement.Operations)
        {
            if (await OperationPolicy.IsAllowedAsync(operation, roles, (definition, ct) => ReadSettingAsync(session.Tenant, definition, ct), cancellationToken))
            {
                context.Succeed(requirement);
                return;
            }
        }
    }

    private async ValueTask<IReadOnlySet<StaffRole>> ReadSettingAsync(TenantId tenant, PermissionSettingDefinition definition, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await unitOfWork.BeginAsync(cancellationToken);
            var db = scope.ServiceProvider.GetRequiredService<AccessDbContext>();
            var row = await db.PermissionSettingValues.AsNoTracking().SingleOrDefaultAsync(s => s.Key == definition.Key, cancellationToken);
            await unitOfWork.RollbackAsync(cancellationToken);
            if (PermissionSettings.ReadStored(definition, row?.Value) is { } granted)
            {
                return granted;
            }

            LogInvalidSetting(logger, definition.Key, tenant.Value);
        }
        catch (DbException)
        {
            LogUnreadableSetting(logger, definition.Key, tenant.Value);
        }
        catch (InvalidOperationException)
        {
            LogUnreadableSetting(logger, definition.Key, tenant.Value);
        }

        return new HashSet<StaffRole>(); // 読めないときの値：広げない
    }

    [LoggerMessage(EventId = 8501, Level = LogLevel.Warning, Message = "権限の設定 {Key} の保存値がいまの定義に合わないため、広げずに判断しました（医療機関 {TenantId}）。")]
    private static partial void LogInvalidSetting(ILogger logger, string key, Guid tenantId);

    [LoggerMessage(EventId = 8502, Level = LogLevel.Warning, Message = "権限の設定 {Key} を読めないため、広げずに判断しました（医療機関 {TenantId}、設定の表を読めない）。")]
    private static partial void LogUnreadableSetting(ILogger logger, string key, Guid tenantId);
}

/// <summary>
/// 操作の権限で拒んだ要求を記録してから、既定の応答（403）を返す（REQ-701 の5：誰が・いつ・何を）。
/// 記録するのは操作の識別子・利用者・日時・接続元だけで、要求の本文やパスの値（患者IDなど）は読まない。
/// 医療機関は認証済みの利用者の所属（AccessMiddleware が設定したもの）から決め、要求の値から決めない。
/// </summary>
internal sealed partial class OperationDenialRecorder(TimeProvider clock, ILogger<OperationDenialRecorder> logger) : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(authorizeResult);
        if (authorizeResult.Forbidden
            && authorizeResult.AuthorizationFailure?.FailedRequirements.OfType<OperationRequirement>().FirstOrDefault() is { } failed
            && context.User.HasClaim(SessionClaims.State, SessionClaims.ActiveState)
            && SessionClaims.Read(context.User) is { } session)
        {
            await RecordAsync(context, session.Tenant, session.User, failed.Operation);
        }

        await _default.HandleAsync(next, context, policy, authorizeResult);
    }

    /// <summary>
    /// 記録は要求の取り消し（接続の切断）と切り離す。要求の <see cref="HttpContext.RequestAborted"/> を渡すと、送ってすぐ接続を切るだけで
    /// 記録を残さずに権限を探れてしまう（PR #125 のコードレビュー 推奨1）。DB が応答しないときに要求を抱え続けないよう、上限の時間だけを付ける。
    /// </summary>
    private static readonly TimeSpan RecordTimeout = TimeSpan.FromSeconds(10);

    private async Task RecordAsync(HttpContext context, TenantId tenant, UserId user, Operation operation)
    {
        using var timeout = new CancellationTokenSource(RecordTimeout);
        var cancellationToken = timeout.Token;
        try
        {
            await using var scope = context.RequestServices.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await unitOfWork.BeginAsync(cancellationToken);
            var db = scope.ServiceProvider.GetRequiredService<AccessDbContext>();
            db.Denials.Add(new AuthorizationDenial
            {
                ActorUserId = user, Operation = operation.Id, OccurredAt = clock.GetUtcNow(),
                ClientAddress = context.Connection.RemoteIpAddress?.ToString(),
            });
            await db.SaveChangesAsync(cancellationToken);
            // 監査ログ（#86）にも、拒否の記録の行と同じトランザクションで残す。要求の値（患者IDなど）は入れない。
            // 医療機関は認証済みの利用者の所属（上で設定したもの）で、要求の値から決めない（audit-integrity-chain.md 4節の注意）。
            scope.ServiceProvider.GetRequiredService<IAuditRecorder>().Record(new AuditEvent(AuditAction.AuthorizationDenied, AuditOutcome.Denied) { Actor = user });
            await unitOfWork.CommitAsync(cancellationToken);
        }
        catch (DbException)
        {
            // 拒むこと自体は変えない（403 のまま）。記録に失敗したことだけを、操作と利用者の内部IDで残す。
            LogRecordFailed(logger, operation.Id, user.Value);
        }
        catch (DbUpdateException)
        {
            LogRecordFailed(logger, operation.Id, user.Value);
        }
        catch (CommitOutcomeUnknownException)
        {
            LogRecordFailed(logger, operation.Id, user.Value); // 記録が残ったか分からない。拒むことは変えない
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            LogRecordFailed(logger, operation.Id, user.Value); // 上限の時間を過ぎた。拒むことは変えない
        }

        LogDenied(logger, operation.Id, user.Value);
    }

    [LoggerMessage(EventId = 8503, Level = LogLevel.Information, Message = "操作 {Operation} を権限がないため拒みました（利用者 {UserId}）。")]
    private static partial void LogDenied(ILogger logger, string operation, Guid userId);

    [LoggerMessage(EventId = 8504, Level = LogLevel.Error, Message = "操作 {Operation} の拒否を記録できませんでした（利用者 {UserId}）。")]
    private static partial void LogRecordFailed(ILogger logger, string operation, Guid userId);
}
