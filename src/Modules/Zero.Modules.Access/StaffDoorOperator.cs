using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;
using Zero.Modules.Tenancy;

namespace Zero.Modules.Access;

/// <summary>
/// 職員を入れる門の、運用者のコマンドの側（docs/specs/db-backup-restore.md 5.2・6.2、#1643）。所有者の接続で動く。HTTP の口にしない。
/// internal にして Zero.Api にだけ見せる。
/// </summary>
internal static class StaffDoorOperator
{
    /// <summary>戻した環境の始まりと、門を開けるときに終えたセッションの理由（access.session.end_reason）。</summary>
    public const string SessionEndReason = "environment_recovered";

    private const string LockTimeout = "60s";

    private const string CountSessionsSql = "SELECT count(*) FROM access.session WHERE ended_at IS NULL";

    private const string EndSessionsSql = "UPDATE access.session SET ended_at = clock_timestamp(), end_reason = @reason WHERE ended_at IS NULL";

    private const string ReviewersSql = "SELECT count(*) FROM access.recovery_reviewer WHERE environment_event_id = @round AND tenant_id = @tenant";

    private const string OpenSql = """
        INSERT INTO access.recovery_opening (environment_event_id, tenant_id, recovered_to, original_stopped, staff_reviewed, staff_informed, opened_by)
        VALUES (@round, @tenant, @to, true, true, true, @by)
        """;

    /// <summary>いまの医療機関（<see cref="OwnerTenantSwitch"/> で設定済み）の、終わっていないセッションの数。</summary>
    public static async Task<long> CountSessionsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(CountSessionsSql, connection, transaction);
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>いまの医療機関の、終わっていないセッションをすべて終え、数を返す。呼ぶ側のトランザクションの中で動く。</summary>
    public static async Task<int> EndSessionsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(EndSessionsSql, connection, transaction);
        command.Parameters.AddWithValue("reason", SessionEndReason);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// 管理者を作る・戻すコマンドが、パスワードを求める前に呼ぶ：門が閉じているのに、今の回が戻した環境でなければ断る（書く前にも、同じトランザクションでもう一度確かめる）。
    /// </summary>
    public static Task RequireRecoveryOrOpenAsync(string ownerConnectionString, TenantId tenant, CancellationToken cancellationToken) =>
        RunAsync(ownerConnectionString, tenant, async (unitOfWork, _) =>
        {
            await StaffDoor.RequireRecoveryOrOpenAsync(unitOfWork, tenant, new UserId(tenant.Value), cancellationToken);
            await unitOfWork.RollbackAsync(cancellationToken);
            return true;
        }, cancellationToken);

    /// <summary>門を開けてよいかを、問いを出す前に確かめ、この回と T を返す。開けられなければ、何も変えずに断る。</summary>
    public static Task<(Guid Round, DateTimeOffset RecoveredTo)> PreviewAsync(string ownerConnectionString, TenantId tenant, CancellationToken cancellationToken) =>
        RunAsync(ownerConnectionString, tenant, async (unitOfWork, _) =>
        {
            var round = await RequireOpenableAsync(unitOfWork, tenant, cancellationToken);
            await unitOfWork.RollbackAsync(cancellationToken);
            return round;
        }, cancellationToken);

    /// <summary>
    /// 門を開ける。条件をロックの後に確かめ直し、同じトランザクションで、この医療機関のセッションをすべて終え、開けた記録と監査を1行ずつ残す。
    /// <paramref name="confirmed"/> は運用者が問いに答えたときの回で、変わっていれば（間に --begin-recovery が動いた）断る。終えたセッションの数を返す。
    /// </summary>
    public static Task<int> OpenAsync(string ownerConnectionString, TenantId tenant, (Guid Round, DateTimeOffset RecoveredTo) confirmed, string by, CancellationToken cancellationToken) =>
        RunAsync(ownerConnectionString, tenant, async (unitOfWork, audit) =>
        {
            var connection = (NpgsqlConnection)unitOfWork.Connection;
            var transaction = (NpgsqlTransaction)unitOfWork.Transaction;
            await using (var timeout = new NpgsqlCommand("SELECT set_config('lock_timeout', @timeout, true)", connection, transaction))
            {
                timeout.Parameters.AddWithValue("timeout", LockTimeout);
                await timeout.ExecuteScalarAsync(cancellationToken);
            }

            await AdminOperationGuard.LockTenantAsync(unitOfWork, tenant, cancellationToken);
            if (await RequireOpenableAsync(unitOfWork, tenant, cancellationToken) != confirmed)
            {
                throw new InvalidOperationException("確かめている間に、--begin-recovery がもう一度動きました。何も変えていません。初めからやり直してください。");
            }

            await using (var open = new NpgsqlCommand(OpenSql, connection, transaction))
            {
                open.Parameters.AddWithValue("round", confirmed.Round);
                open.Parameters.AddWithValue("tenant", tenant.Value);
                open.Parameters.AddWithValue("to", confirmed.RecoveredTo.UtcDateTime);
                open.Parameters.AddWithValue("by", by);
                await open.ExecuteNonQueryAsync(cancellationToken);
            }

            var ended = await EndSessionsAsync(connection, transaction, cancellationToken);
            audit.Record(new AuditEvent(AuditAction.RecoveryStaffOpened, AuditOutcome.Succeeded) { Target = new AuditTarget(AuditTargetType.EnvironmentEvent, AuditTargetId.From(confirmed.Round)) });
            await unitOfWork.CommitAsync(cancellationToken);
            return ended;
        }, cancellationToken);

    private static async Task<(Guid Round, DateTimeOffset RecoveredTo)> RequireOpenableAsync(IUnitOfWork unitOfWork, TenantId tenant, CancellationToken cancellationToken)
    {
        var door = await StaffDoor.ReadAsync(unitOfWork, tenant, new UserId(tenant.Value), cancellationToken); // 利用者は見ない（どの利用者にも当たらない値を渡す）
        if (door.IsOpen)
        {
            throw new InvalidOperationException("この医療機関には、職員がもう入れます。何も変えていません。");
        }

        if (door.Environment.Kind != TenantEnvironmentKind.Recovered || door.Environment.Round is not { } round)
        {
            throw new RecoveryRequiredException();
        }

        if (door.Environment.RecoveredTo is not { } recoveredTo)
        {
            throw new RecoveryRequiredException(
                "戻した時点（T）が分からないままです。分かってから --begin-recovery をもう一度動かしてください（迷ったら、古いほうの時刻）。何も変えていません。");
        }

        await using var command = new NpgsqlCommand(ReviewersSql, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
        command.Parameters.AddWithValue("round", round);
        command.Parameters.AddWithValue("tenant", tenant.Value);
        return (long)(await command.ExecuteScalarAsync(cancellationToken))! > 0
            ? (round, recoveredTo)
            : throw new InvalidOperationException(
                "この回の見直し役がいません。先に --recover-admin で管理者を戻し、その人が職員と権限を見直してから、もう一度使ってください。何も変えていません。");
    }

    private static async Task<T> RunAsync<T>(string ownerConnectionString, TenantId tenant, Func<IUnitOfWork, IAuditRecorder, Task<T>> work, CancellationToken cancellationToken)
    {
        await using var services = AccessOperator.OwnerServices(ownerConnectionString);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(cancellationToken);
        try
        {
            return await work(unitOfWork, scope.ServiceProvider.GetRequiredService<IAuditRecorder>());
        }
        catch (CommitOutcomeUnknownException ex)
        {
            throw new InvalidOperationException("DB との接続が切れて、変わったかどうかが分かりません。もう一度使うと、開いていれば「もう入れます」と出ます。", ex);
        }
    }
}
