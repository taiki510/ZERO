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
/// </summary>
internal sealed class LabResultDocumentUses(DocumentsDb db) : ILabResultDocumentUses
{
    /// <summary>s は差し込みの行。結び付けの ID が同じなら時刻を問わない（保存と取消がほぼ同時のとき、now() の前後が、実際の順と入れ替わりうる）。</summary>
    private const string Used = """
        JOIN unnest(@l::uuid[], @r::uuid[], @p::uuid[], @at::timestamptz[]) AS l(link_id, report_id, patient_id, unlinked_at)
            ON s.lab_report_id = l.report_id AND s.patient_id = l.patient_id AND (s.lab_link_id = l.link_id OR s.inserted_at < l.unlinked_at)
        """;

    public async Task<IReadOnlyList<LabResultDocumentUse>> ListAsync(IReadOnlyCollection<UnlinkedLabResult> unlinked, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(unlinked);
        return unlinked.Count == 0 ? [] : await db.QueryAsync($"""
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
            cancellationToken, ("l", unlinked.Select(u => u.LinkId.Value).ToArray()), ("r", unlinked.Select(u => u.ReportId.Value).ToArray()),
            ("p", unlinked.Select(u => u.PatientId.Value).ToArray()), ("at", unlinked.Select(u => u.UnlinkedAt.UtcDateTime).ToArray()));
    }
}
