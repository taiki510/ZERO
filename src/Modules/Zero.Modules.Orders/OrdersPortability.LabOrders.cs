using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Kernel.Tenancy;
using Zero.Modules.Reception;

namespace Zero.Modules.Orders;

/// <summary>検査の指示の版の1行の事実（billing-medical-data.md 12.10。請求用コードは行が指す版の値で、ない版は null）。</summary>
public sealed record PortableLabOrderItemFacts(int OrderItemNo, string TestCode, string TestName, string? ClaimCode);

/// <summary>
/// 検査の指示の版の事実（billing-medical-data.md 12.10 の取り込みの確かめ）。値は送る明細を作る道（<see cref="IEncounterLabOrdersForBilling.ListAsync"/>）と同じ表から読む。
/// <see cref="ToString"/> は版の ID だけを出す（検査の名前をログに出さない）。
/// </summary>
/// <param name="Timing">検査の日（same_day・next_visit・date）。</param>
/// <param name="Destination">外注か院内か（outside・inside）。</param>
public sealed record PortableLabOrderVersionFacts(
    LabOrderVersionId Version, LabOrderId LabOrder, PatientId Patient, EncounterId Encounter, string Timing, string Destination, IReadOnlyList<PortableLabOrderItemFacts> Items)
{
    public override string ToString() => Version.ToString();
}

/// <summary>
/// 取り込みの中で、会計連携の行（送った検査の明細・「直した」の写し）が指す検査の指示の版を確かめる公開の口（billing-medical-data.md 12.10）。Orders の取り込みの後に呼ぶ。
/// 作業の単位のトランザクションの中で、アプリの接続（行単位のセキュリティの内側）で、いまの医療機関の中だけを引く。
/// </summary>
public interface IPortableLabOrderCheck
{
    /// <summary>いまの医療機関の検査の指示の版の事実。見えない版（存在しない・別の医療機関の版）は結果に含めない。</summary>
    Task<IReadOnlyDictionary<LabOrderVersionId, PortableLabOrderVersionFacts>> GetVersionsAsync(
        IReadOnlyCollection<LabOrderVersionId> versions, CancellationToken cancellationToken);
}

internal sealed class PortableLabOrderCheck(IUnitOfWork unitOfWork, ITenantContext tenantContext) : IPortableLabOrderCheck
{
    public async Task<IReadOnlyDictionary<LabOrderVersionId, PortableLabOrderVersionFacts>> GetVersionsAsync(
        IReadOnlyCollection<LabOrderVersionId> versions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(versions);
        var ids = versions.Select(v => v.Value).Distinct().ToArray();
        var result = new Dictionary<LabOrderVersionId, PortableLabOrderVersionFacts>();
        if (ids.Length == 0)
        {
            return result;
        }

        // 版の ID だけで引かず、いまの医療機関（@tenant）の中だけを引く。行単位のセキュリティも別の医療機関の行を見せない（二重の守り。病名の口と同じ）。
        var rows = new List<(Guid Version, Guid Order, Guid Patient, Guid Encounter, string Timing, string Destination, PortableLabOrderItemFacts Item)>();
        await using (var command = PortableSql.Command(unitOfWork, tenantContext, """
            SELECT v.id, o.id, o.patient_id, o.encounter_id, c.timing, c.destination, i.item_no, i.test_code, i.test_name, t.claim_code
            FROM orders.lab_order_version v
            JOIN orders.lab_order o ON o.tenant_id = v.tenant_id AND o.id = v.lab_order_id
            JOIN orders.lab_order_content c ON c.tenant_id = v.tenant_id AND c.id = v.content_id
            JOIN orders.lab_order_item i ON i.tenant_id = c.tenant_id AND i.content_id = c.id
            LEFT JOIN orders.lab_test t ON t.tenant_id = i.tenant_id AND t.release_id = i.test_release_id AND t.code = i.test_code
            WHERE v.tenant_id = @tenant AND o.tenant_id = @tenant AND v.id = ANY (@ids)
            ORDER BY v.id, i.item_no
            """))
        {
            command.Parameters.AddWithValue("ids", ids);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add((reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetString(4), reader.GetString(5),
                    new PortableLabOrderItemFacts(reader.GetInt16(6), reader.GetString(7), reader.GetString(8), reader.IsDBNull(9) ? null : reader.GetString(9))));
            }
        }

        foreach (var g in rows.GroupBy(r => r.Version))
        {
            var first = g.First();
            var version = LabOrderVersionId.From(first.Version);
            result[version] = new PortableLabOrderVersionFacts(version, LabOrderId.From(first.Order), PatientId.From(first.Patient), EncounterId.From(first.Encounter),
                first.Timing, first.Destination, [.. g.Select(r => r.Item)]);
        }

        return result;
    }
}
