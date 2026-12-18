using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Reception;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 受付の手での戻しを、会計連携の台帳の事実で止める（docs/specs/reception-list-remaining.md 5.2、ADR-0055 の決定3）。
/// 受付について、送信（来院の登録・中途データなど。世代と結果を問わない）の行、会計の結果の照会・確定の行、終わり（auto_send_outcome）のない
/// 確定と同時の送信の仕事（auto_send_request）のどれかが1件でもあれば止める。終わった仕事だけ・患者の対応だけ・受付の結び付け（visit_link）だけでは止めない。
/// 台帳を読むだけで、ロックを取らない（BillingLink の書き込みはどれも先に受付の行をロックするので、Reception がロックした下で読めば食い違わない）。
/// </summary>
internal sealed class RevertBlockers(IUnitOfWork unitOfWork, ITenantContext tenant) : IEncounterRevertBlockers
{
    private const string Sql = """
        SELECT e.id FROM unnest(@e) AS e(id)
        WHERE EXISTS (SELECT 1 FROM billing_link.submission s WHERE s.tenant_id = @t AND s.encounter_id = e.id)
           OR EXISTS (SELECT 1 FROM billing_link.settlement_inquiry q WHERE q.tenant_id = @t AND q.encounter_id = e.id)
           OR EXISTS (SELECT 1 FROM billing_link.settlement_confirmation c WHERE c.tenant_id = @t AND c.encounter_id = e.id)
           OR EXISTS (SELECT 1 FROM billing_link.auto_send_request r
                      WHERE r.tenant_id = @t AND r.encounter_id = e.id
                        AND NOT EXISTS (SELECT 1 FROM billing_link.auto_send_outcome o WHERE o.tenant_id = r.tenant_id AND o.request_id = r.id))
        """;

    public async Task<IReadOnlyDictionary<EncounterId, EncounterRevertBlocker>> GetAsync(IReadOnlyCollection<EncounterSummary> encounters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encounters);
        var result = new Dictionary<EncounterId, EncounterRevertBlocker>();
        if (encounters.Count == 0)
        {
            return result;
        }

        await unitOfWork.BeginAsync(cancellationToken);
        await using var command = new NpgsqlCommand(Sql, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
        command.Parameters.AddWithValue("t", tenant.Required.Value);
        command.Parameters.AddWithValue("e", encounters.Select(e => e.EncounterId.Value).Distinct().ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result[EncounterId.From(reader.GetGuid(0))] = EncounterRevertBlocker.BillingActivity;
        }

        return result;
    }
}
