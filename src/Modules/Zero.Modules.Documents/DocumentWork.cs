using Zero.Kernel.Identifiers;
using Zero.Modules.Orders;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.Documents;

/// <summary>受付に残る文書：受付の取消を止める判定（documents.md 6.6）と、残りの一覧（reception-list-remaining.md 5.2）。</summary>
internal sealed class DocumentEncounterWork(DocumentsDb db) : IEncounterRecordPresence, IEncounterOpenWork
{
    public string RecordKind => "document";

    public async Task<bool> HasAnyRecordAsync(EncounterId encounter, CancellationToken cancellationToken) => (await GetAsync(encounter, cancellationToken)).Count > 0;

    /// <summary>書きかけ（訂正の下書きを除く）と、確定して取消していない文書を、それぞれ数える。</summary>
    public async Task<IReadOnlyList<EncounterOpenWorkItem>> GetAsync(EncounterId encounter, CancellationToken cancellationToken)
    {
        var (drafts, finalized) = (await db.QueryAsync($"""
            SELECT count(*) FILTER (WHERE EXISTS (SELECT 1 FROM documents.document_draft d WHERE d.tenant_id = c.tenant_id AND d.document_id = c.id AND d.version_number = 1
                                                    AND {DocumentStore.LiveDraftCondition}))::int,
                   count(*) FILTER (WHERE EXISTS (SELECT 1 FROM documents.document_version v WHERE v.tenant_id = c.tenant_id AND v.document_id = c.id)
                                      AND NOT EXISTS (SELECT 1 FROM documents.document_cancellation x WHERE x.tenant_id = c.tenant_id AND x.document_id = c.id))::int
            FROM documents.document c WHERE c.encounter_id = @e
            """, r => (r.GetInt32(0), r.GetInt32(1)), cancellationToken, ("e", encounter.Value))).Single();
        return new[]
        {
            new EncounterOpenWorkItem(RecordKind, EncounterOpenWorkState.Draft, drafts), new EncounterOpenWorkItem(RecordKind, EncounterOpenWorkState.Finalized, finalized),
        }.Where(i => i.Count > 0).ToList();
    }
}

/// <summary>
/// 取り消した結び付けに頼っていた文書の版（古い版・取消した文書を含む）と、書きかけの下書き（外した行・破棄した下書きを除く）。患者の情報を返さない。
/// 出所の状態は「報告と患者」で決まる（<see cref="SourceReader"/>）ので、ここも報告と患者で探す（documents.md 6.7）。差し込んだときの結び付けの ID だけで探すと、
/// 同じ患者へ結び付け直して「今の値」に戻った文書が、結び付け直した側の取消の知らせから落ちる。取消より後に差し込んだ値は、後の結び付けの値なので除く。
/// 取り消していない結び付け（残っている報告。unlinked_at が NULL）では、その報告の値を差し込んだ文書を、時刻で絞らず全部出す（7.4.4）。
/// </summary>
internal sealed class LabResultDocumentUses(DocumentsDb db) : ILabResultDocumentUses
{
    /// <summary>s は差し込みの行。結び付けの ID が同じなら時刻を問わない（保存と取消がほぼ同時のとき、now() の前後が、実際の順と入れ替わりうる）。</summary>
    private const string Used = """
        JOIN unnest(@l::uuid[], @r::uuid[], @p::uuid[], @at::timestamptz[]) AS l(link_id, report_id, patient_id, unlinked_at)
            ON s.lab_report_id = l.report_id AND s.patient_id = l.patient_id AND (l.unlinked_at IS NULL OR s.lab_link_id = l.link_id OR s.inserted_at < l.unlinked_at)
        """;

    public async Task<IReadOnlyList<LabResultDocumentUse>> ListAsync(IReadOnlyCollection<NoticedLabLink> links, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(links);
        if (links.Count == 0)
        {
            return [];
        }

        var uses = await UsesAsync(links, cancellationToken);

        // 紙が外に出たか（6.7）。渡すための印刷・交付・写し（目的ごと）を分けて読む。1つにまとめると、紹介先・開示先への連絡が漏れる。
        var ids = uses.Select(u => u.DocumentId.Value).Distinct().ToArray();
        var printed = (await db.QueryAsync("""
            SELECT v.document_id, v.version_number, p.purpose, (max(p.printed_at) AT TIME ZONE 'Asia/Tokyo')::date
            FROM documents.document_print p JOIN documents.document_version v ON v.tenant_id = p.tenant_id AND v.id = p.version_id
            WHERE p.document_id = ANY(@d) GROUP BY v.document_id, v.version_number, p.print_kind, p.purpose ORDER BY p.purpose
            """, r => (Key: (r.GetGuid(0), r.GetInt32(1)), Purpose: DocumentsDb.Text(r, 2), On: r.GetFieldValue<DateOnly>(3)), cancellationToken, ("d", ids))).ToLookup(x => x.Key);
        var handed = (await db.QueryAsync("""
            SELECT v.document_id, v.version_number, (max(h.handed_at) AT TIME ZONE 'Asia/Tokyo')::date
            FROM documents.document_handover h JOIN documents.document_version v ON v.tenant_id = h.tenant_id AND v.id = h.version_id
            WHERE h.document_id = ANY(@d) GROUP BY v.document_id, v.version_number
            """, r => (Key: (r.GetGuid(0), r.GetInt32(1)), On: r.GetFieldValue<DateOnly>(2)), cancellationToken, ("d", ids))).ToDictionary(x => x.Key, x => x.On);
        return uses.Select(u =>
        {
            var key = (u.DocumentId.Value, u.VersionNumber);
            return u.Draft ? u : u with
            {
                HandoutPrinted = printed[key].Any(p => p.Purpose is null),
                LastHandedOverOn = handed.TryGetValue(key, out var on) ? on : null,
                Copies = printed[key].Where(p => p.Purpose is not null).Select(p => new LabResultDocumentCopy(p.Purpose!, p.On)).ToList(),
            };
        }).ToList();
    }

    private async Task<List<LabResultDocumentUse>> UsesAsync(IReadOnlyCollection<NoticedLabLink> links, CancellationToken cancellationToken) =>
        await db.QueryAsync($"""
            SELECT DISTINCT l.link_id, c.id, c.kind, v.version_number, v.finalized_by,
                NOT EXISTS (SELECT 1 FROM documents.document_version n WHERE n.tenant_id = v.tenant_id AND n.document_id = v.document_id AND n.version_number > v.version_number),
                EXISTS (SELECT 1 FROM documents.document_cancellation x WHERE x.tenant_id = c.tenant_id AND x.document_id = c.id), false
            FROM documents.version_source s {Used} JOIN documents.document_version v ON v.tenant_id = s.tenant_id AND v.id = s.version_id
                JOIN documents.document c ON c.tenant_id = v.tenant_id AND c.id = v.document_id
            UNION ALL
            SELECT DISTINCT l.link_id, c.id, c.kind, d.version_number, NULL::uuid, false, false, true
            FROM documents.draft_source s {Used} JOIN documents.document_draft d ON d.tenant_id = s.tenant_id AND d.document_id = s.document_id
                AND d.version_number = s.version_number AND d.attempt_number = s.attempt_number JOIN documents.document c ON c.tenant_id = d.tenant_id AND c.id = d.document_id
            WHERE s.removed_revision IS NULL AND {DocumentStore.LiveDraftCondition}
            ORDER BY 2, 4
            """, r => new LabResultDocumentUse(new LabResultLinkRef(r.GetGuid(0)), new DocumentRef(r.GetGuid(1)), r.GetString(2), r.GetInt32(3),
                DocumentsDb.Nullable<Guid>(r, 4) is { } by ? new StaffId(by) : null, r.GetBoolean(5), r.GetBoolean(6), r.GetBoolean(7)),
            cancellationToken, ("l", links.Select(u => u.LinkId.Value).ToArray()), ("r", links.Select(u => u.ReportId.Value).ToArray()),
            ("p", links.Select(u => u.PatientId.Value).ToArray()), ("at", links.Select(u => u.UnlinkedAt?.UtcDateTime).ToArray()));
}
