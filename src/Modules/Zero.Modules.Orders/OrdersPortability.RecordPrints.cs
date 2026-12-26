using Zero.Kernel.Portability;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

/// <summary>
/// 書き出しから入れた、記録の印刷が指す結び付けの確かめ（docs/specs/documents.md 7.4.4、#550 の D）。印刷の表は Records にあり、結び付けは Orders にあって外部キーを
/// 張れないので、検査結果の取り込みの後にここで照らす。時刻の前後は比べない。後で取り消された結び付けは拒まない。
/// </summary>
internal sealed partial class OrdersPortableSection
{
    /// <summary>印刷の結び付けが、その報告・その患者のものでない。</summary>
    internal const string PrintLinkMismatchRule = "orders.record_print_link_mismatch";

    /// <summary>検査結果を引用した版の印刷に、その報告の結び付けの行がなく、その患者への取消もない。</summary>
    internal const string PrintLinkMissingRule = "orders.record_print_link_missing";

    private async Task CheckRecordPrintsAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        var printed = await recordPrints.GetReportsAsync(cancellationToken);
        if (printed.Count == 0)
        {
            return; // 結び付けの行は、引用のある印刷にしか付かない（Records の取り込みが確かめている）
        }

        // どの行も、検査結果の取り込みが ID の重なりと参照を確かめた後。
        var links = reader.Rows(LabLink).ToDictionary(r => r.Uuid("id"));
        foreach (var p in await recordPrints.GetLinksAsync(cancellationToken))
        {
            if (!links.TryGetValue(p.Link.Value, out var link))
            {
                throw new PortableImportException(recordPrints.LinkPath, null, "labLinkId", "reference.missing");
            }

            if (link.Uuid("reportId") != p.Report.Value || link.Uuid("patientId") != p.Patient.Value)
            {
                throw new PortableImportException(recordPrints.LinkPath, null, "labLinkId", PrintLinkMismatchRule);
            }
        }

        // 行がないのは、刷ったときに取り消されていた報告だけ。引用は結び付きが生きているときに確定し、取消の行は消えないので、正しい書き出しには必ず取消がある。
        // 行が落ちたまま入ると、後の取消が刷った医師に出なくなる。後で結び付け直されていてもよい。
        var unlinked = reader.Rows(LabUnlink).Select(u => links[u.Uuid("linkId")]).Select(l => (l.Uuid("patientId"), l.Uuid("reportId"))).ToHashSet();
        if (printed.Any(p => !p.HasLink && !unlinked.Contains((p.Patient.Value, p.Report.Value))))
        {
            throw new PortableImportException(recordPrints.PrintPath, null, "id", PrintLinkMissingRule);
        }
    }
}
