using Zero.Kernel.Portability;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

/// <summary>
/// 書き出しから入れた、検査結果を出所とする引用の確かめ（docs/specs/record-quotations.md 9.3、#535）。引用の表は Records にあり、出所（報告・値・結び付け）は
/// Orders にあって外部キーを張れないので、検査結果の取り込みの後にここで照らす。引用の時刻に今の値だったかは、時刻では決まらないので確かめない（読むときの状態が出す）。
/// </summary>
internal sealed partial class OrdersPortableSection
{
    private async Task CheckRecordQuotationsAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        var quotations = await recordQuotations.GetLabQuotationsAsync(cancellationToken);
        if (quotations.Count == 0)
        {
            return;
        }

        // どの行も、検査結果の取り込みが ID の重なりと参照を確かめた後。
        var results = reader.Rows(LabResult).ToDictionary(r => r.Uuid("id"));
        var reports = reader.Rows(LabReport).ToDictionary(r => r.Uuid("id"));
        var links = reader.Rows(LabLink).ToDictionary(r => r.Uuid("id"));
        foreach (var q in quotations)
        {
            if (!results.TryGetValue(q.Result.Value, out var result))
            {
                throw Refused("sourceId", "reference.missing");
            }

            if (result.Uuid("reportId") != q.Report.Value)
            {
                throw Refused("labReportId", "orders.quotation_source_mismatch");
            }

            if (result.Number16("versionNumber") != q.ResultVersion)
            {
                throw Refused("labResultVersion", "orders.quotation_source_mismatch");
            }

            // 取り消した結び付けでもよい（引用した後に取り消せる。引用の時刻に生きていたかは確かめない）。
            if (!links.TryGetValue(q.Link.Value, out var link) || link.Uuid("reportId") != q.Report.Value || link.Uuid("patientId") != q.Patient.Value)
            {
                throw Refused("labLinkId", "orders.quotation_link_mismatch");
            }

            var field = !string.Equals(result.Text("itemName"), q.ItemName, StringComparison.Ordinal) ? "itemName"
                : !string.Equals(result.Text("valueText"), q.ValueText, StringComparison.Ordinal) ? "valueText"
                : !string.Equals(result.Text("unit"), q.Unit, StringComparison.Ordinal) ? "unit"
                : reports[q.Report.Value].Date("collectedOn") != q.CollectedOn ? "collectedOn"
                : null;
            if (field is not null)
            {
                throw Refused(field, "orders.quotation_snapshot_mismatch");
            }
        }

        PortableImportException Refused(string field, string rule) => new(recordQuotations.FilePath, null, field, rule);
    }
}
