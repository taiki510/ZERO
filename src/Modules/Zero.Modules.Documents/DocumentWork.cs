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

/// <summary>結び付けの値を差し込んだ文書の版（古い版・取消した文書を含む）と、書きかけの下書き（外した行・破棄した下書きを除く）。患者の情報を返さない。</summary>
internal sealed class LabResultDocumentUses(DocumentsDb db) : ILabResultDocumentUses
{
    public async Task<IReadOnlyList<LabResultDocumentUse>> ListAsync(IReadOnlyCollection<LabResultLinkRef> links, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(links);
        return links.Count == 0 ? [] : await db.QueryAsync($"""
            SELECT DISTINCT s.lab_link_id, c.id, c.kind, v.version_number, v.finalized_by,
                NOT EXISTS (SELECT 1 FROM documents.document_version n WHERE n.tenant_id = v.tenant_id AND n.document_id = v.document_id AND n.version_number > v.version_number),
                EXISTS (SELECT 1 FROM documents.document_cancellation x WHERE x.tenant_id = c.tenant_id AND x.document_id = c.id), false
            FROM documents.version_source s JOIN documents.document_version v ON v.tenant_id = s.tenant_id AND v.id = s.version_id
                JOIN documents.document c ON c.tenant_id = v.tenant_id AND c.id = v.document_id WHERE s.lab_link_id = ANY(@l)
            UNION ALL
            SELECT DISTINCT s.lab_link_id, c.id, c.kind, d.version_number, NULL::uuid, false, false, true
            FROM documents.draft_source s JOIN documents.document_draft d ON d.tenant_id = s.tenant_id AND d.document_id = s.document_id AND d.version_number = s.version_number
                AND d.attempt_number = s.attempt_number JOIN documents.document c ON c.tenant_id = d.tenant_id AND c.id = d.document_id
            WHERE s.lab_link_id = ANY(@l) AND s.removed_revision IS NULL AND {DocumentStore.LiveDraftCondition}
            ORDER BY 2, 4
            """, r => new LabResultDocumentUse(new LabResultLinkRef(r.GetGuid(0)), new DocumentRef(r.GetGuid(1)), r.GetString(2), r.GetInt32(3),
                DocumentsDb.Nullable<Guid>(r, 4) is { } by ? new StaffId(by) : null, r.GetBoolean(5), r.GetBoolean(6), r.GetBoolean(7)),
            cancellationToken, ("l", links.Select(l => l.Value).ToArray()));
    }
}
