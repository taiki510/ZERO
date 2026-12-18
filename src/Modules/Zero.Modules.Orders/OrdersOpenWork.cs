using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;

namespace Zero.Modules.Orders;

/// <summary>
/// 受付に残る指示（docs/specs/reception-list-remaining.md 4.4・5.2 の <see cref="IEncounterOpenWork"/>）：処方・検査の指示・栄養指導の依頼は、
/// 確定も破棄もしていない下書き（訂正の下書きを含む）と、確定して取消していない指示。病名は確定して取消していないもの（下書きを持たない）。
/// 種類と件数だけで、中身・患者の値・書き手は返さない。受付の取消の判定（<see cref="IEncounterRecordPresence"/>）とは別の、表示のための口。
/// </summary>
internal sealed class OrdersOpenWork(PrescriptionStore db) : IEncounterOpenWork
{
    private const string Sql = """
        SELECT 'prescription', 'draft', count(*) FROM orders.prescription_draft d
            JOIN orders.prescription p ON p.tenant_id = d.tenant_id AND p.id = d.prescription_id
            WHERE p.encounter_id = @e AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL
        UNION ALL
        SELECT 'prescription', 'finalized', count(*) FROM orders.prescription p
            WHERE p.encounter_id = @e
              AND EXISTS (SELECT 1 FROM orders.prescription_version v WHERE v.tenant_id = p.tenant_id AND v.prescription_id = p.id)
              AND NOT EXISTS (SELECT 1 FROM orders.prescription_cancellation c WHERE c.tenant_id = p.tenant_id AND c.prescription_id = p.id)
        UNION ALL
        SELECT 'lab_order', 'draft', count(*) FROM orders.lab_order_draft d
            JOIN orders.lab_order o ON o.tenant_id = d.tenant_id AND o.id = d.lab_order_id
            WHERE o.encounter_id = @e AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL
        UNION ALL
        SELECT 'lab_order', 'finalized', count(*) FROM orders.lab_order o
            WHERE o.encounter_id = @e
              AND EXISTS (SELECT 1 FROM orders.lab_order_version v WHERE v.tenant_id = o.tenant_id AND v.lab_order_id = o.id)
              AND NOT EXISTS (SELECT 1 FROM orders.lab_order_cancellation x WHERE x.tenant_id = o.tenant_id AND x.lab_order_id = o.id)
        UNION ALL
        SELECT 'nutrition_request', 'draft', count(*) FROM orders.nutrition_request_draft d
            JOIN orders.nutrition_request o ON o.tenant_id = d.tenant_id AND o.id = d.nutrition_request_id
            WHERE o.encounter_id = @e AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL
        UNION ALL
        SELECT 'nutrition_request', 'finalized', count(*) FROM orders.nutrition_request o
            WHERE o.encounter_id = @e
              AND EXISTS (SELECT 1 FROM orders.nutrition_request_version v WHERE v.tenant_id = o.tenant_id AND v.nutrition_request_id = o.id)
              AND NOT EXISTS (SELECT 1 FROM orders.nutrition_request_cancellation x WHERE x.tenant_id = o.tenant_id AND x.nutrition_request_id = o.id)
        UNION ALL
        SELECT 'disease', 'finalized', count(DISTINCT v.disease_id) FROM orders.disease_version v
            WHERE v.encounter_id = @e
              AND NOT EXISTS (SELECT 1 FROM orders.disease_cancellation c WHERE c.tenant_id = v.tenant_id AND c.disease_id = v.disease_id)
        """;

    public async Task<IReadOnlyList<EncounterOpenWorkItem>> GetAsync(EncounterId encounter, CancellationToken cancellationToken)
    {
        var rows = await db.QueryAsync(Sql, r => (Kind: r.GetString(0), State: r.GetString(1), Count: r.GetInt64(2)), cancellationToken, ("e", encounter.Value));
        return rows.Where(r => r.Count > 0)
            .Select(r => new EncounterOpenWorkItem(r.Kind, r.State == "draft" ? EncounterOpenWorkState.Draft : EncounterOpenWorkState.Finalized, checked((int)r.Count)))
            .ToList();
    }
}
