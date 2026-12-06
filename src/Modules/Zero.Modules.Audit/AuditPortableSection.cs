using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Kernel.Chain;
using Zero.Kernel.Data;
using Zero.Kernel.Portability;
using Zero.Kernel.Tenancy;

namespace Zero.Modules.Audit;

/// <summary>書き出し・取り込みの登録（運用者の手順が組み立てる。docs/specs/tenant-export.md 3節）。</summary>
public static class AuditPortability
{
    /// <summary>監査の記録庫の部分（<see cref="ITenantPortableSection"/>）を登録する。AddZeroKernel・AddAuditModule の後に呼ぶ。</summary>
    public static IServiceCollection AddAuditPortability(this IServiceCollection services)
    {
        services.AddScoped<ITenantPortableSection, AuditPortableSection>();
        return services;
    }
}

/// <summary>
/// 監査の記録庫（docs/specs/tenant-export.md 2.3節・4.1節、ADR-0028 の決定4）。ハッシュ値ごとそのまま書き出す。
/// 取り込みでは連鎖の共通部品で検証するだけで、取り込み先の表には入れない（計算済みのハッシュ値を持つ記録を稼働中の連鎖に書く口を作らない）。
/// </summary>
internal sealed class AuditPortableSection(IUnitOfWork unitOfWork, ITenantContext tenantContext) : ITenantPortableSection
{
    public const string ManifestEntryName = "auditArchive";

    internal static readonly PortableItemType Entry = new("audit.audit_entry", "audit/audit_entry.ndjson",
    [
        "chainKind", "chainSeq", "entryId", "occurredAt", "actorKind", "actorUserId", "action", "outcome", "patientId", "targetType", "targetId",
        "purpose", "accessReason", "clientAddress", "correlationId", "formatVersion", "prevHash", "entryHash",
    ]);

    internal static readonly PortableItemType Checkpoint = new("audit.chain_checkpoint", "audit/chain_checkpoint.ndjson",
        ["chainKind", "chainSeq", "entryHash", "createdAt", "formatVersion"]);

    public string Section => "audit";

    public IReadOnlyList<PortableItemType> ItemTypes { get; } = [Entry, Checkpoint];

    public async Task ExportAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        await WriteAsync(writer, Entry, """
            SELECT chain_kind, chain_seq, entry_id, occurred_at, actor_kind, actor_user_id, action, outcome, patient_id, target_type, target_id,
                   purpose, access_reason, host(client_address), correlation_id, format_version, prev_hash, entry_hash
            FROM audit.audit_entry WHERE tenant_id = @tenant ORDER BY chain_kind COLLATE "C", chain_seq
            """, cancellationToken);
        await WriteAsync(writer, Checkpoint, """
            SELECT chain_kind, chain_seq, entry_hash, created_at, format_version
            FROM audit.chain_checkpoint WHERE tenant_id = @tenant ORDER BY chain_kind COLLATE "C", chain_seq
            """, cancellationToken);

        // 目録の auditArchive：連鎖ごとの末尾（5.2節）。同じ読み取りの時点で読む。
        var chains = new JsonArray();
        await using (var command = Command("""
            SELECT DISTINCT ON (chain_kind) chain_kind, chain_seq, entry_hash FROM audit.audit_entry WHERE tenant_id = @tenant
            ORDER BY chain_kind, chain_seq DESC
            """))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                chains.Add(new JsonObject
                {
                    ["chainKind"] = reader.GetString(0),
                    ["lastSeq"] = reader.GetInt64(1),
                    ["lastHash"] = Convert.ToHexStringLower(reader.GetFieldValue<byte[]>(2)),
                });
            }
        }

        writer.SetManifestEntry(ManifestEntryName, new JsonObject { ["chains"] = chains });
    }

    /// <summary>記録庫を連鎖の共通部品で検証する（6.2節の2。番号の連続、前のハッシュ値、各記録のハッシュ値、要約値、目録の末尾との一致）。</summary>
    public Task ValidateAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var tenant = tenantContext.Required;
        var entries = reader.Rows(Entry);
        var checkpoints = reader.Rows(Checkpoint);
        var expected = ReadManifestChains(reader);

        var kinds = entries.Select(e => e.Text("chainKind")).Concat(checkpoints.Select(c => c.Text("chainKind"))).Distinct(StringComparer.Ordinal).ToList();
        var verified = new Dictionary<string, (long LastSeq, string LastHash)>(StringComparer.Ordinal);
        foreach (var code in kinds)
        {
            if (!ChainKind.TryParse(code, out var kind))
            {
                throw entries.Concat(checkpoints).First(r => r.Text("chainKind") == code).Violation("chainKind", "audit_archive.unknown_chain");
            }

            var kindCheckpoints = checkpoints.Where(c => c.Text("chainKind") == code)
                .Select(c => new ChainCheckpoint(tenant, kind, c.Number("chainSeq"), HashOf(c, "entryHash"), new DateTimeOffset(c.Timestamp("createdAt"), TimeSpan.Zero)))
                .ToList();
            var kindEntries = entries.Where(e => e.Text("chainKind") == code).ToList();
            var last = kindEntries.Count == 0 ? 0 : kindEntries[^1].Number("chainSeq");
            var verification = new ChainVerification(kind, tenant, kindCheckpoints, last);
            foreach (var e in kindEntries)
            {
                var fields = AuditChainFields.Of(
                    new DateTimeOffset(e.Timestamp("occurredAt"), TimeSpan.Zero), e.Text("actorKind"), e.NullableUuid("actorUserId"), e.Text("action"), e.Text("outcome"),
                    e.NullableUuid("patientId"), e.NullableText("targetType"), e.NullableUuid("targetId"), e.NullableText("purpose"), e.NullableText("accessReason"),
                    e.NullableInet("clientAddress"), e.Uuid("correlationId"));
                if (!verification.Accept(new ChainRecord(e.Number("chainSeq"), e.Number16("formatVersion"), HashOf(e, "prevHash"), HashOf(e, "entryHash"), fields)))
                {
                    break;
                }
            }

            var result = verification.Finish();
            if (!result.IsClean)
            {
                var first = result.Anomalies.Count > 0 ? result.Anomalies[0].Sequence : last;
                var row = kindEntries.FirstOrDefault(e => e.Number("chainSeq") == first);
                throw row is not null
                    ? row.Violation("entryHash", "audit_archive.chain_broken")
                    : new PortableImportException(Entry.Path, null, null, "audit_archive.chain_broken");
            }

            if (kindEntries.Count > 0)
            {
                verified[code] = (last, Convert.ToHexStringLower(HashOf(kindEntries[^1], "entryHash").ToArray()));
            }
        }

        // 目録の末尾と一致すること（記録庫の後ろを切り取った細工を見つける）。
        if (expected.Count != verified.Count
            || expected.Any(e => !verified.TryGetValue(e.Key, out var v) || v.LastSeq != e.Value.LastSeq || !string.Equals(v.LastHash, e.Value.LastHash, StringComparison.Ordinal)))
        {
            throw new PortableImportException("manifest.json", null, ManifestEntryName, "audit_archive.end_mismatch");
        }

        return Task.CompletedTask;
    }

    /// <summary>取り込み先の稼働中の連鎖には入れない（2.3節）。取り込みの記録は、運用者の手順が番号1として書く（6.2節の6）。</summary>
    public Task ImportAsync(IPortableReader reader, CancellationToken cancellationToken) => Task.CompletedTask;

    private static Dictionary<string, (long LastSeq, string LastHash)> ReadManifestChains(IPortableReader reader)
    {
        var result = new Dictionary<string, (long, string)>(StringComparer.Ordinal);
        if (reader.ManifestEntry(ManifestEntryName)?["chains"] is not JsonArray chains)
        {
            throw new PortableImportException("manifest.json", null, ManifestEntryName, "audit_archive.manifest_missing");
        }

        foreach (var chain in chains)
        {
            if (chain is not JsonObject c
                || c["chainKind"] is not JsonValue k || !k.TryGetValue<string>(out var kind)
                || c["lastSeq"] is not JsonValue s || !s.TryGetValue<long>(out var seq)
                || c["lastHash"] is not JsonValue h || !h.TryGetValue<string>(out var hash)
                || !result.TryAdd(kind, (seq, hash)))
            {
                throw new PortableImportException("manifest.json", null, ManifestEntryName, "audit_archive.manifest_invalid");
            }
        }

        return result;
    }

    private static ChainHash HashOf(PortableRow row, string field)
    {
        var bytes = row.Hex(field);
        return bytes.Length == ChainHash.Length ? ChainHash.From(bytes) : throw row.Violation(field, "value.not_hash");
    }

    private async Task WriteAsync(IPortableWriter writer, PortableItemType itemType, string sql, CancellationToken cancellationToken)
    {
        await using var command = Command(sql);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await writer.WriteAsync(itemType, reader, cancellationToken);
    }

    private NpgsqlCommand Command(string sql)
    {
        // CA2100 抑制の理由：sql の呼び出し元は、この区画の固定の文字列だけ（上の呼び出しを確認。補間なし）。外からの入力は入らない。値は @tenant のパラメータで渡す。
#pragma warning disable CA2100
        var command = new NpgsqlCommand(sql, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
#pragma warning restore CA2100
        command.Parameters.AddWithValue("tenant", tenantContext.Required.Value);
        return command;
    }
}
