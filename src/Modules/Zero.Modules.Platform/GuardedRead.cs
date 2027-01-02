using Npgsql;

namespace Zero.Modules.Platform;

/// <summary>
/// 門の判定のための読み（docs/specs/db-backup-restore.md 5.3、ADR-0072）。読めないこと（表がない、権限がない、関数を呼べない）を「分からない」として返し、
/// 呼ぶ側に門を閉じさせる。トランザクションの中の失敗はそのトランザクション全体を使えなくするので、セーブポイントを置いて読み、失敗したらそこまで戻す。
/// 時間切れや接続の失敗は「読めない」と扱わない（そのまま投げる。応答は 503）。
/// </summary>
public static class GuardedRead
{
    private const string Savepoint = "SAVEPOINT zero_guarded_read";
    private const string Release = "RELEASE SAVEPOINT zero_guarded_read";
    private const string RollBack = "ROLLBACK TO SAVEPOINT zero_guarded_read; RELEASE SAVEPOINT zero_guarded_read";

    /// <summary>1行だけ読む。行がなければ <c>(true, null)</c>、読めなければ <c>(false, null)</c>。</summary>
    public static async Task<(bool Readable, T? Row)> SingleRowAsync<T>(
        NpgsqlConnection connection, NpgsqlTransaction transaction, NpgsqlBatchCommand query, Func<NpgsqlDataReader, T> map, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(map);
        try
        {
            T? row = null;
            await using var batch = new NpgsqlBatch(connection, transaction) { BatchCommands = { new NpgsqlBatchCommand(Savepoint), query, new NpgsqlBatchCommand(Release) } };
            await using var reader = await batch.ExecuteReaderAsync(cancellationToken);
            do
            {
                while (await reader.ReadAsync(cancellationToken))
                {
                    row ??= map(reader);
                }
            }
            while (await reader.NextResultAsync(cancellationToken));

            return (true, row);
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn or PostgresErrorCodes.UndefinedFunction
                                               or PostgresErrorCodes.InvalidSchemaName or PostgresErrorCodes.InsufficientPrivilege)
        {
            await using var rollback = new NpgsqlCommand(RollBack, connection, transaction);
            await rollback.ExecuteNonQueryAsync(cancellationToken);
            return (false, null);
        }
    }
}
