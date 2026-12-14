using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Orders;
using Zero.Modules.Reception;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 病名の版を送った受付（docs/specs/diseases.md 15.4。Orders が定める口 <see cref="IDiseaseSubmissionFacts"/> の実装。#470）。
/// 「取消すとその受付に送った後に変わった印が付く」受付を、印の判定（<see cref="EncounterLedger.ChangedAfterSubmission"/>）と同じ材料で決める：
/// 取消の受付・来院がレセコンにない受付・レセコンの受付を取り消した受付を除き、処方・病名の基準 M があり、印の比べに使う送った病名の版の集まり
/// （基準の送信に「レセコンで直した」の記録があればその写し、なければ M の明細）に、渡した版のどれかを含む受付。Orders の表は読まない。
/// </summary>
internal sealed class DiseaseSubmissionFacts(IUnitOfWork unitOfWork, ITenantContext tenant, EncounterLedgerReader reader, IEncounterDirectory encounters)
    : IDiseaseSubmissionFacts
{
    public async Task<IReadOnlyList<EncounterId>> ListSentEncountersAsync(IReadOnlyCollection<DiseaseVersionId> versions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(versions);
        var wanted = versions.Select(v => v.Value).Distinct().ToArray();
        if (wanted.Length == 0)
        {
            return [];
        }

        // 候補：その版を明細か「レセコンで直した」の写しに持つ受付。
        var candidates = new List<Guid>();
        await unitOfWork.BeginAsync(cancellationToken);
        // CA2100 抑制の理由：SQL は定数だけ。値はパラメータで渡す。
#pragma warning disable CA2100
        await using (var command = new NpgsqlCommand("""
            SELECT DISTINCT s.encounter_id FROM billing_link.submission s
            JOIN billing_link.submission_disease_item d ON d.tenant_id = s.tenant_id AND d.submission_id = s.id
            WHERE s.tenant_id = @t AND d.disease_version_id = ANY(@v)
            UNION
            SELECT DISTINCT r.encounter_id FROM billing_link.manual_resolution r
            WHERE r.tenant_id = @t AND r.disease_versions && @v
            """, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction))
#pragma warning restore CA2100
        {
            command.Parameters.AddWithValue("t", tenant.Required.Value);
            command.Parameters.AddWithValue("v", wanted);
            await using var rows = await command.ExecuteReaderAsync(cancellationToken);
            while (await rows.ReadAsync(cancellationToken))
            {
                candidates.Add(rows.GetGuid(0));
            }
        }

        if (candidates.Count == 0)
        {
            return [];
        }

        var ledgers = await reader.ReadAsync(candidates.Select(EncounterId.From).ToList(), cancellationToken);
        var result = new List<(EncounterId Encounter, DateTimeOffset AcceptedAt)>();
        foreach (var (encounter, ledger) in ledgers)
        {
            var summary = await encounters.GetAsync(encounter, cancellationToken);
            if (summary is null || summary.Status == EncounterStatus.Cancelled || !ledger.VisitPresentAtReceipt || ledger.ReceiptVisitCancelled
                || ledger.PrescriptionBasis is not { } md || ledger.RecordBasis is not { } basis)
            {
                continue;
            }

            var sent = ledger.LatestResolutionOn(basis.Id)?.DiseaseVersions ?? md.DiseaseVersions;
            if (sent.Any(wanted.Contains))
            {
                result.Add((encounter, summary.AcceptedAt));
            }
        }

        return [.. result.OrderBy(x => x.AcceptedAt).ThenBy(x => x.Encounter.Value).Select(x => x.Encounter)];
    }
}
