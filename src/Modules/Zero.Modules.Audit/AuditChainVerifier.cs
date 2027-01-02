using System.Net;
using System.Runtime.CompilerServices;
using Npgsql;
using Zero.Kernel.Chain;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;

namespace Zero.Modules.Audit;

/// <summary>
/// (a) の要約値の置き場所：<c>audit.chain_checkpoint</c> の表（docs/specs/audit-integrity-chain.md 3.3・6節）。
/// 実行用の DB 利用者には INSERT と SELECT しかないので、同じ番号がすでにあれば何もしない（ON CONFLICT DO NOTHING）。
/// </summary>
internal sealed class TableCheckpointSink(IUnitOfWork unitOfWork) : IChainCheckpointSink
{
    public async Task WriteAsync(ChainCheckpoint checkpoint, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO audit.chain_checkpoint (tenant_id, chain_kind, chain_seq, entry_hash, created_at, format_version)
            VALUES (@tenant, @kind, @seq, @hash, clock_timestamp(), @version)
            ON CONFLICT (tenant_id, chain_kind, chain_seq) DO NOTHING
            """,
            (NpgsqlConnection)unitOfWork.Connection,
            (NpgsqlTransaction)unitOfWork.Transaction);
        command.Parameters.AddWithValue("tenant", checkpoint.Tenant.Value);
        command.Parameters.AddWithValue("kind", checkpoint.Kind.Code);
        command.Parameters.AddWithValue("seq", checkpoint.Sequence);
        command.Parameters.AddWithValue("hash", checkpoint.EntryHash.ToArray());
        command.Parameters.AddWithValue("version", ChainFormatVersion.Current);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async IAsyncEnumerable<ChainCheckpoint> ReadAsync(TenantId tenant, ChainKind kind, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(kind);
        await using var command = new NpgsqlCommand(
            "SELECT chain_seq, entry_hash, created_at FROM audit.chain_checkpoint WHERE tenant_id = @tenant AND chain_kind = @kind ORDER BY chain_seq",
            (NpgsqlConnection)unitOfWork.Connection,
            (NpgsqlTransaction)unitOfWork.Transaction);
        command.Parameters.AddWithValue("tenant", tenant.Value);
        command.Parameters.AddWithValue("kind", kind.Code);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var hash = reader.GetFieldValue<byte[]>(1);
            if (hash.Length != ChainHash.Length)
            {
                continue; // CHECK で入らない形。入っていても要約値として使わない（その番号の記録は検証で別に確かめる）
            }

            yield return new ChainCheckpoint(tenant, kind, reader.GetInt64(0), ChainHash.From(hash), new DateTimeOffset(reader.GetFieldValue<DateTime>(2), TimeSpan.Zero));
        }
    }
}

/// <summary>検証の実行の結果（応答の形）。</summary>
internal sealed record ChainVerificationRun(ChainVerificationResult Result, long? CheckpointSequence);

/// <summary>
/// 監査の連鎖の検証（docs/specs/audit-integrity-chain.md 3.3節「検証の要求の中の順序」、5節）。
/// (1) その時点の末尾の番号 N を決める → (2) 1〜N を検証する → (3) 異常がなければ N の要約値を作る →
/// (4) 検証の実行の記録（audit.chain_verified）を連鎖の末尾に足す（その検証の対象にも要約値にも入らない）。
/// </summary>
internal sealed class AuditChainVerifier(IUnitOfWork unitOfWork, ITenantContext tenantContext, IChainCheckpointSink checkpoints, IAuditRecorder recorder)
{
    private const string MaxSql = "SELECT coalesce(max(chain_seq), 0) FROM audit.audit_entry WHERE tenant_id = @tenant AND chain_kind = @kind";

    private const string EntriesSql = """
        SELECT chain_seq, format_version, prev_hash, entry_hash, occurred_at, actor_kind, actor_user_id, action, outcome, patient_id,
               target_type, target_id, purpose, access_reason, client_address, correlation_id
        FROM audit.audit_entry
        WHERE tenant_id = @tenant AND chain_kind = @kind AND chain_seq <= @last
        ORDER BY chain_seq
        """;

    /// <summary>作業の単位のトランザクションの中で呼ぶ。コミットは呼び出し側が行う（検証の実行の記録はコミットの直前に書かれる）。</summary>
    public async Task<ChainVerificationRun> VerifyAsync(ChainKind kind, CancellationToken cancellationToken)
    {
        var (result, lastEntryHash) = await CheckAsync(kind, cancellationToken);
        long? checkpointSequence = null;
        if (result.IsClean && result.VerifiedThrough > 0 && lastEntryHash is { } lastHash)
        {
            await checkpoints.WriteAsync(new ChainCheckpoint(tenantContext.Required, kind, result.VerifiedThrough, lastHash, DateTimeOffset.MinValue), cancellationToken);
            checkpointSequence = result.VerifiedThrough;
        }

        recorder.Record(new AuditEvent(AuditAction.ChainVerified, result.IsClean ? AuditOutcome.Succeeded : AuditOutcome.Failed));
        return new ChainVerificationRun(result, checkpointSequence);
    }

    /// <summary>読むだけの部分（運用者の <c>--verify-audit-chains</c> も使う）。要約値も、検証の実行の記録も書かない。末尾の欠けは、保存済みの要約値と照らして見つける。</summary>
    public async Task<(ChainVerificationResult Result, ChainHash? LastEntryHash)> CheckAsync(ChainKind kind, CancellationToken cancellationToken)
    {
        var tenant = tenantContext.Required;
        var connection = (NpgsqlConnection)unitOfWork.Connection;
        var transaction = (NpgsqlTransaction)unitOfWork.Transaction;

        long last;
        await using (var max = new NpgsqlCommand(MaxSql, connection, transaction))
        {
            max.Parameters.AddWithValue("tenant", tenant.Value);
            max.Parameters.AddWithValue("kind", kind.Code);
            last = (long)(await max.ExecuteScalarAsync(cancellationToken))!;
        }

        var stored = new List<ChainCheckpoint>();
        await foreach (var checkpoint in checkpoints.ReadAsync(tenant, kind, cancellationToken))
        {
            stored.Add(checkpoint);
        }

        // 記録は1件ずつ読みながら確かめ、全件をメモリに持たない（PR #140 のセキュリティレビュー R-5）。異常が上限に達したら読むのをやめる。
        var verification = new ChainVerification(kind, tenant, stored, last);
        await using (var command = new NpgsqlCommand(EntriesSql, connection, transaction))
        {
            command.Parameters.AddWithValue("tenant", tenant.Value);
            command.Parameters.AddWithValue("kind", kind.Code);
            command.Parameters.AddWithValue("last", last);
            await using var r = await command.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                var fields = AuditChainFields.Of(
                    new DateTimeOffset(r.GetFieldValue<DateTime>(4), TimeSpan.Zero), r.GetString(5), Opt<Guid>(r, 6), r.GetString(7), r.GetString(8),
                    Opt<Guid>(r, 9), r.IsDBNull(10) ? null : r.GetString(10), Opt<Guid>(r, 11), r.IsDBNull(12) ? null : r.GetString(12),
                    r.IsDBNull(13) ? null : r.GetString(13), r.IsDBNull(14) ? null : r.GetFieldValue<IPAddress>(14), r.GetGuid(15));
                if (!verification.Accept(new ChainRecord(r.GetInt64(0), r.GetInt16(1), HashOf(r.GetFieldValue<byte[]>(2)), HashOf(r.GetFieldValue<byte[]>(3)), fields)))
                {
                    break;
                }
            }
        }

        return (verification.Finish(), verification.LastEntryHash);
    }

    /// <summary>CHECK で入らない長さのハッシュ値も、検証では例外にせず「合わない値」として扱う。</summary>
    private static ChainHash HashOf(byte[] bytes) =>
        bytes.Length == ChainHash.Length ? ChainHash.From(bytes) : ChainHash.From(System.Security.Cryptography.SHA256.HashData(bytes));

    private static T? Opt<T>(NpgsqlDataReader reader, int ordinal)
        where T : struct => reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<T>(ordinal);
}
