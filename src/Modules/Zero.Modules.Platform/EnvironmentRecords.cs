using System.Data;
using Npgsql;

namespace Zero.Modules.Platform;

/// <summary>
/// 今いる環境の状態（<see cref="EnvironmentRecords.ReadCurrentAsync"/>）。<paramref name="Round"/> は「回」（環境の記録の行の ID）で、門の確かめの行がこれを指す。
/// <paramref name="RecoveredTo"/> は戻した時点 T。分からなければ null（門は開けられない）。
/// </summary>
public sealed record CurrentEnvironment(Guid Round, bool IsRecovery, DateTimeOffset? RecoveredTo);

/// <summary>
/// 環境の記録 <c>platform.environment_event</c>（docs/specs/db-backup-restore.md 5.2、ADR-0072）。DB が「どの環境のものか」を持ち、今いる環境と照らす。
/// 書くのは所有者の接続で動く運用者のコマンドだけで、アプリは読むだけ。追記だけ（書き換え・削除はトリガーが管理者にも断る）。
/// <para>
/// 表は移行の SQL で作り、EF のモデルに入れない：EF の保存はトランザクションの中で自動のセーブポイントを置き、行の <c>xmin</c> が
/// <c>written_xid</c>（トランザクションの番号）と合わなくなって、「ここで書いた行」に見えなくなるため。
/// </para>
/// </summary>
public static class EnvironmentRecords
{
    /// <summary>今の環境を表す組（クラスタの識別子と DB の番号）に合う行のうち、番号が最も大きい1行だけを見る。別の組の行は読まない。</summary>
    private const string CurrentSql = """
        SELECT e.id, e.kind, e.recovered_to, e.written_xid = e.xmin AS written_here
        FROM platform.environment_event e
        JOIN pg_control_system() c ON c.system_identifier = e.system_identifier
        JOIN pg_database d ON d.oid = e.database_oid AND d.datname = current_database()
        ORDER BY e.seq DESC, e.recorded_at DESC
        LIMIT 1
        """;

    // 表をロックして、この組の最大の番号に1を足す。時刻は時計のずれで前後し、自動採番は復元で値が戻らないことがあるので、どちらも使わない（5.2）。
    private const string LockSql = "LOCK TABLE platform.environment_event IN SHARE ROW EXCLUSIVE MODE";

    private const string InsertSql = """
        INSERT INTO platform.environment_event (id, seq, system_identifier, database_oid, written_xid, kind, recovered_to, backup_id, recorded_by, note)
        SELECT @id,
               1 + coalesce((SELECT max(x.seq) FROM platform.environment_event x WHERE x.system_identifier = c.system_identifier AND x.database_oid = d.oid), 0),
               c.system_identifier, d.oid, pg_current_xact_id()::xid, @kind, @to, @backup, @by, @note
        FROM pg_control_system() c, pg_database d WHERE d.datname = current_database()
        """;

    /// <summary>
    /// 今の環境。行がない・読めない・最後の行が「ここで書いた行」でない（写しから入った）ときは null で、呼ぶ側は門を閉じる。
    /// トランザクションの中で呼ぶ。
    /// </summary>
    public static async Task<CurrentEnvironment?> ReadCurrentAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        var (_, row) = await GuardedRead.SingleRowAsync(connection, transaction, new NpgsqlBatchCommand(CurrentSql), r => new Row(
            r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : new DateTimeOffset(r.GetFieldValue<DateTime>(2), TimeSpan.Zero), r.GetBoolean(3)), cancellationToken);
        return row switch
        {
            { WrittenHere: true, Kind: "initial" } => new CurrentEnvironment(row.Id, IsRecovery: false, null),
            { WrittenHere: true, Kind: "recovery" } => new CurrentEnvironment(row.Id, IsRecovery: true, row.RecoveredTo),
            _ => null,
        };
    }

    /// <summary>
    /// 何もないところから作った環境として記録する。空の DB に初めて --migrate を動かしたときだけ呼ぶ（<c>DatabaseMigrator</c>）。
    /// 移行の SQL に書くと、この表ができる前の世代を戻して移行したときに、門が最初から開く（5.2）。
    /// </summary>
    public static async Task RecordInitialAsync(string ownerConnectionString, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        await using var connection = new NpgsqlConnection(ownerConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await InsertAsync(connection, transaction, "initial", null, null, null, null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// 戻した環境（または戻したものとして扱う環境）として記録する。呼ぶ側のトランザクションの中で書き、コミットは呼ぶ側が行う。
    /// セーブポイントの中で呼んではならない（行の番号が合わなくなる。合わなければ <see cref="InvalidOperationException"/>）。
    /// </summary>
    public static Task<CurrentEnvironment> RecordRecoveryAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, DateTimeOffset? recoveredTo, string? backupId, string recordedBy, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recordedBy);
        return InsertAsync(connection, transaction, "recovery", recoveredTo, backupId, recordedBy, null, cancellationToken);
    }

    private static async Task<CurrentEnvironment> InsertAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string kind, DateTimeOffset? recoveredTo, string? backupId, string? recordedBy, string? note, CancellationToken cancellationToken)
    {
        await using (var lockTable = new NpgsqlCommand(LockSql, connection, transaction))
        {
            await lockTable.ExecuteNonQueryAsync(cancellationToken);
        }

        var id = Guid.NewGuid();
        await using (var insert = new NpgsqlCommand(InsertSql, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("kind", kind);
            insert.Parameters.Add(new NpgsqlParameter("to", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = (object?)recoveredTo?.UtcDateTime ?? DBNull.Value });
            insert.Parameters.Add(new NpgsqlParameter("backup", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)backupId ?? DBNull.Value });
            insert.Parameters.Add(new NpgsqlParameter("by", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)recordedBy ?? DBNull.Value });
            insert.Parameters.Add(new NpgsqlParameter("note", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)note ?? DBNull.Value });
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        // 書いた行が「ここで書いた行」として読めるかを、コミットの前に確かめる（5.2）。
        var current = await ReadCurrentAsync(connection, transaction, cancellationToken);
        return current is { } written && written.Round == id
            ? written
            : throw new InvalidOperationException("環境の記録を書きましたが、ここで書いた行として読み直せません。何も変えずに止めます。");
    }

    private sealed record Row(Guid Id, string Kind, DateTimeOffset? RecoveredTo, bool WrittenHere);
}
