using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Access;

/// <summary>
/// ログインの失敗のロックを消す処理（docs/specs/authentication.md 12.5・12.6節）。管理者の再設定・ロック解除（<see cref="AuthService"/>）と、
/// 運用者のコマンド（<see cref="StaffAccountOperator"/>）が同じ処理を使う。
/// </summary>
internal static class LoginLocks
{
    // RETURNING は書き換えた後の値を返すので、書き換える前の期限は同じ行をロックして読んだ副問い合わせから返す。
    private const string ClearSourceLocksSql = """
        UPDATE access.login_source_state s SET consecutive_failures = 0, locked_until = NULL
        FROM (SELECT tenant_id, user_id, source, locked_until FROM access.login_source_state WHERE user_id = @user FOR UPDATE) old
        WHERE s.tenant_id = old.tenant_id AND s.user_id = old.user_id AND s.source = old.source
          AND (s.consecutive_failures <> 0 OR s.locked_until IS NOT NULL)
        RETURNING old.locked_until
        """;

    /// <summary>
    /// その利用者のすべての接続元の回数とロック、なじみのない接続元の合計とロックを消す。
    /// なじみの記録（last_success_at）は残す。いま効いているロックが1つでも解けたら true。利用者の行はロック済みであること。
    /// </summary>
    public static async Task<bool> ClearAsync(IUnitOfWork unitOfWork, UserAccount user, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var released = user.UnfamiliarLockedUntil > now;
        user.UnfamiliarFailureCount = 0;
        user.UnfamiliarWindowStartedAt = null;
        user.UnfamiliarLockedUntil = null;

        await using var command = new NpgsqlCommand(ClearSourceLocksSql, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
        command.Parameters.AddWithValue("user", user.Id.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            released |= !reader.IsDBNull(0) && reader.GetFieldValue<DateTimeOffset>(0) > now;
        }

        return released;
    }

    /// <summary>接続元ごとのロックが今かかっている利用者と、いちばん遅い終わりの時刻（職員の一覧。staff-administration.md 10.1）。接続元は返さない。</summary>
    public static async Task<Dictionary<UserId, DateTimeOffset>> ReadSourceLocksAsync(IUnitOfWork unitOfWork, TenantId tenant, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT user_id, max(locked_until) FROM access.login_source_state WHERE tenant_id = @tenant AND locked_until > @now GROUP BY user_id",
            (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
        command.Parameters.AddWithValue("tenant", tenant.Value);
        command.Parameters.AddWithValue("now", now);
        var locks = new Dictionary<UserId, DateTimeOffset>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            locks[new UserId(reader.GetGuid(0))] = reader.GetFieldValue<DateTimeOffset>(1);
        }

        return locks;
    }
}
