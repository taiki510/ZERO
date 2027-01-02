using Microsoft.AspNetCore.Builder;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Tenancy;

namespace Zero.Modules.Access;

/// <summary>画面に知らせる、戻した環境のこと（セッションの応答の <c>environment</c>。authentication.md 7.1節）。始めからの環境では null。</summary>
/// <param name="Reviewing">使い始める前の見直しの間（門が閉じていて、見直し役として入っている）か。</param>
/// <param name="RestoredTo">戻した時点 T。分からなければ null（見直しの間だけありうる）。</param>
internal sealed record EnvironmentNotice(bool Reviewing, DateTimeOffset? RestoredTo)
{
    public const string ReviewingPhase = "reviewing";
    public const string OpenPhase = "open";
}

/// <summary>
/// 職員を入れる門（docs/specs/db-backup-restore.md 5.3・6.2、ADR-0072、#1643）。ログインと、要求ごとのセッションの確かめの両方が見る。
/// 閉じている間に入れるのは、この回の見直し役（運用者のコマンドが戻した・作った管理者）だけ。
/// </summary>
internal sealed record StaffDoor(TenantEnvironment Environment, bool IsOpen, bool IsReviewer)
{
    private const string ConfirmationSql = """
        SELECT EXISTS (SELECT 1 FROM access.recovery_opening o WHERE o.environment_event_id = @round AND o.tenant_id = @tenant),
               EXISTS (SELECT 1 FROM access.recovery_reviewer r WHERE r.environment_event_id = @round AND r.tenant_id = @tenant AND r.user_id = @user)
        """;

    private const string AddReviewerSql =
        "INSERT INTO access.recovery_reviewer (environment_event_id, tenant_id, user_id) VALUES (@round, @tenant, @user) ON CONFLICT DO NOTHING";

    /// <summary>入れるか（門が開いているか、見直し役）。</summary>
    public bool Admits => IsOpen || IsReviewer;

    /// <summary>画面に知らせること。門が閉じていて見直し役でない人には応答を返さないので、値を作らない。</summary>
    public EnvironmentNotice? Notice =>
        Environment.Kind == TenantEnvironmentKind.Recovered && Admits ? new EnvironmentNotice(Reviewing: !IsOpen, Environment.RecoveredTo) : null;

    /// <summary>
    /// 門の状態を読む。医療機関を設定したトランザクションの中で呼ぶ。医療機関・利用者が分からないとき（ログインの入口の失敗）も、同じ文を同じ順に送る
    /// （authentication.md 12.7節の2）。環境の記録が読めないことは例外にせず、閉じる側に倒す。
    /// </summary>
    public static async Task<StaffDoor> ReadAsync(IUnitOfWork unitOfWork, TenantId? tenant, UserId user, CancellationToken cancellationToken)
    {
        var connection = (NpgsqlConnection)unitOfWork.Connection;
        var transaction = (NpgsqlTransaction)unitOfWork.Transaction;
        var environment = await TenantEnvironment.ReadAsync(connection, transaction, tenant, cancellationToken);
        await using var command = new NpgsqlCommand(ConfirmationSql, connection, transaction);
        command.Parameters.AddWithValue("round", environment.Round ?? Guid.Empty);
        command.Parameters.AddWithValue("tenant", tenant?.Value ?? Guid.Empty);
        command.Parameters.AddWithValue("user", user.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        var (opened, reviewer) = (reader.GetBoolean(0), reader.GetBoolean(1));
        var open = environment.Kind switch
        {
            TenantEnvironmentKind.CreatedHere or TenantEnvironmentKind.ImportedHere => true,
            TenantEnvironmentKind.Recovered => environment.CanBeConfirmed && opened,
            _ => false,
        };
        return new StaffDoor(environment, open, !open && environment.Kind == TenantEnvironmentKind.Recovered && reviewer);
    }

    /// <summary>
    /// 運用者が管理者を戻す・作ってよい状態かを確かめる。門が閉じているのに今の回が戻した環境でなければ、先に --begin-recovery が要る
    /// （環境の記録がないまま資格情報を替えると、見直し役にならない人の鍵だけが替わる）。違えば <see cref="RecoveryRequiredException"/>。
    /// </summary>
    public static async Task<StaffDoor> RequireRecoveryOrOpenAsync(IUnitOfWork unitOfWork, TenantId tenant, UserId user, CancellationToken cancellationToken)
    {
        var door = await ReadAsync(unitOfWork, tenant, user, cancellationToken);
        return door.IsOpen || door.Environment.Kind == TenantEnvironmentKind.Recovered ? door : throw new RecoveryRequiredException();
    }

    /// <summary>門が閉じている間に運用者が戻した・作った管理者を、この回の見直し役として残す。資格情報の変更と同じトランザクションで呼ぶ。利用者の行を先に保存しておく。</summary>
    public async Task RecordReviewerAsync(IUnitOfWork unitOfWork, TenantId tenant, UserId user, CancellationToken cancellationToken)
    {
        if (IsOpen || Environment.Round is not { } round)
        {
            return;
        }

        await using var command = new NpgsqlCommand(AddReviewerSql, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
        command.Parameters.AddWithValue("round", round);
        command.Parameters.AddWithValue("tenant", tenant.Value);
        command.Parameters.AddWithValue("user", user.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

/// <summary>
/// 門が閉じている間も、見直し役が使える口の目印（db-backup-restore.md 6.2）。付けない口は、認証なしの口を除いてすべて 403 <c>environment-not-open</c>。
/// パスの前置きでは判断しない：<c>/api/admin/</c> などに後から足した口が、黙って開くため。口ごとに1つずつ付ける。
/// </summary>
public sealed class AllowedWhileReviewingMetadata
{
    internal static readonly AllowedWhileReviewingMetadata Instance = new();

    private AllowedWhileReviewingMetadata()
    {
    }
}

internal static class StaffDoorEndpoints
{
    /// <summary>403 の種類。画面は type で見分ける。</summary>
    public const string NotOpenType = "urn:zero:problem:environment-not-open";

    /// <summary>
    /// 見直しの間に画面へ返す権限（職員と権限の見直しに要るものだけ）。業務の操作は、口が閉じているので、権限の一覧にも出さない。
    /// 職種（roles）は変えない。サーバーの認可はこれに頼らない（口の目印と、操作ごとの認可が決める）。
    /// </summary>
    private static readonly HashSet<string> ReviewPermissions = new(StringComparer.Ordinal)
    {
        AccessModule.AdminPermission, Operation.SecurityReviewConfirm.Id, Operation.SettingsRead.Id, Operation.SettingsUpdate.Id, Operation.StaffApprove.Id, Operation.StaffManage.Id,
        Operation.StaffRead.Id, Operation.StaffRolesRead.Id, Operation.StaffRolesUpdate.Id, Operation.UserCredentialsUpdate.Id,
    };

    /// <summary>この口を、見直しの間も見直し役に通す。</summary>
    public static TBuilder AllowWhileReviewing<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder => builder.WithMetadata(AllowedWhileReviewingMetadata.Instance);

    public static IReadOnlyList<string> Reviewing(IReadOnlyList<string> permissions) => [.. permissions.Where(ReviewPermissions.Contains)];

    /// <summary>門が閉じているときの応答。ログインの入口では、どの失敗も同じ本文にする（誰が見直し役か、利用者がいるかを探らせない）。</summary>
    public static Microsoft.AspNetCore.Http.IResult NotOpen() => Microsoft.AspNetCore.Http.Results.Problem(
        type: NotOpenType, title: "戻した環境の確かめが終わっていないため、使えません", statusCode: Microsoft.AspNetCore.Http.StatusCodes.Status403Forbidden);
}
