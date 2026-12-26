using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Audit;

namespace Zero.Modules.Records;

/// <summary>書き出しから入れた、記録の印刷が指す検査結果の結び付け1つ（documents.md 7.4.4）。</summary>
public readonly record struct PortablePrintedLabLink(Guid PrintId, StaffId PrintedBy, PatientId Patient, LabReportRef Report, LabResultLinkRef Link);

/// <summary>書き出しから入れた印刷の版が引用した検査結果の報告1つ。<see cref="HasLink"/> は、刷ったときに生きていた結び付けの行があるか。</summary>
public readonly record struct PortablePrintedLabReport(PatientId Patient, LabReportRef Report, bool HasLink);

/// <summary>
/// 取り込みの中で、検査結果の側（Orders）が、記録の印刷が指す結び付けを確かめる公開の口（documents.md 7.4.4、#550 の D）。結び付けは Orders にあって外部キーを張れない。
/// Records の取り込みの後に呼ぶ。
/// </summary>
public interface IPortableRecordPrintCheck
{
    /// <summary>印刷の行のファイル（拒む理由に出す）。</summary>
    string PrintPath { get; }

    /// <summary>印刷の結び付けの行のファイル（拒む理由に出す）。</summary>
    string LinkPath { get; }

    /// <summary>いまの医療機関の、印刷が指す結び付けのすべて。</summary>
    Task<IReadOnlyList<PortablePrintedLabLink>> GetLinksAsync(CancellationToken cancellationToken);

    /// <summary>いまの医療機関の、刷った版が引用した検査結果の報告のすべて（印刷と報告の組ごとに1つ）。</summary>
    Task<IReadOnlyList<PortablePrintedLabReport>> GetReportsAsync(CancellationToken cancellationToken);
}

internal sealed class PortableRecordPrintCheck(IUnitOfWork unitOfWork, ITenantContext tenantContext) : IPortableRecordPrintCheck
{
    public string PrintPath => RecordsPortableSection.VersionPrint.Path;

    public string LinkPath => RecordsPortableSection.VersionPrintLabLink.Path;

    public async Task<IReadOnlyList<PortablePrintedLabLink>> GetLinksAsync(CancellationToken cancellationToken)
    {
        var result = new List<PortablePrintedLabLink>();
        await using var command = PortableSql.Command(unitOfWork, tenantContext, """
            SELECT l.print_id, p.printed_by, l.patient_id, l.lab_report_id, l.lab_link_id
            FROM records.record_version_print_lab_link l JOIN records.record_version_print p ON p.tenant_id = l.tenant_id AND p.id = l.print_id
            WHERE l.tenant_id = @tenant ORDER BY l.print_id, l.lab_report_id
            """);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new PortablePrintedLabLink(
                reader.GetGuid(0), new StaffId(reader.GetGuid(1)), new PatientId(reader.GetGuid(2)), LabReportRef.From(reader.GetGuid(3)), LabResultLinkRef.From(reader.GetGuid(4))));
        }

        return result;
    }

    public async Task<IReadOnlyList<PortablePrintedLabReport>> GetReportsAsync(CancellationToken cancellationToken)
    {
        var result = new List<PortablePrintedLabReport>();
        await using var command = PortableSql.Command(unitOfWork, tenantContext, """
            SELECT DISTINCT p.id, p.patient_id, q.lab_report_id,
                   EXISTS (SELECT 1 FROM records.record_version_print_lab_link l WHERE l.tenant_id = p.tenant_id AND l.print_id = p.id AND l.lab_report_id = q.lab_report_id)
            FROM records.record_version_print p JOIN records.record_version_quotation q ON q.tenant_id = p.tenant_id AND q.version_id = p.version_id
            WHERE p.tenant_id = @tenant AND q.source_kind = 'lab_result'
            """);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new PortablePrintedLabReport(new PatientId(reader.GetGuid(1)), LabReportRef.From(reader.GetGuid(2)), reader.GetBoolean(3)));
        }

        return result;
    }
}

/// <summary>
/// 記録の版の印刷の書き出し・取り込み（docs/specs/documents.md 7.4.4、tenant-export.md 32節、#550 の D）。2つの表の全部の列を書き、書き出したまま入れる。
/// 刷った職員は**刷った時点で**医師だったことを照らす（後で職種が変わっても拒まない）。時刻の前後は比べない。結び付けが実在するかは Orders の取り込みが見る。
/// </summary>
internal sealed partial class RecordsPortableSection
{
    internal static readonly PortableItemType VersionPrint = new("records.record_version_print", "records/record_version_print.ndjson",
        ["id", "versionId", "recordId", "patientId", "purpose", "layoutVersion", "pageCount", "printedAt", "printedBy"], RecordsPortability.PrintSinceFormatVersion);

    internal static readonly PortableItemType VersionPrintLabLink = new("records.record_version_print_lab_link", "records/record_version_print_lab_link.ndjson",
        ["printId", "patientId", "labReportId", "labLinkId"], RecordsPortability.PrintSinceFormatVersion);

    /// <summary>印刷の結び付けの報告が、刷った版の引用にない。</summary>
    internal const string PrintLinkNotQuotedRule = "records.print_link_not_quoted";

    private async Task ExportPrintsAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, VersionPrint, """
            SELECT id, version_id, record_id, patient_id, purpose, layout_version, page_count, printed_at, printed_by
            FROM records.record_version_print WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, VersionPrintLabLink, """
            SELECT print_id, patient_id, lab_report_id, lab_link_id
            FROM records.record_version_print_lab_link WHERE tenant_id = @tenant ORDER BY print_id, lab_report_id
            """, cancellationToken);
    }

    /// <summary>確かめ終えた印刷の行と、その結び付けの行。</summary>
    private sealed record PrintsIn(IReadOnlyList<PortableRow> Prints, IReadOnlyList<PortableRow> Links);

    /// <summary>印刷の行を読み、Records の中で決まることを確かめる。何も書かない。刷った職員は <paramref name="staffUses"/> に足す（職種は呼ぶ側がまとめて照らす）。</summary>
    private static PrintsIn ReadPrints(IPortableReader reader, Dictionary<RecordVersionId, (RecordId Record, PatientId Patient)> versions,
        List<(PortableRow Row, string Field, PortableStaffUse Use)> staffUses)
    {
        var prints = new Dictionary<Guid, PortableRow>();
        foreach (var row in reader.Rows(VersionPrint))
        {
            if (!prints.TryAdd(row.Uuid("id"), row))
            {
                throw row.Violation("id", "value.duplicate");
            }

            if (!versions.TryGetValue(row.Id<RecordVersionId>("versionId"), out var version) || row.Id<RecordId>("recordId") != version.Record)
            {
                throw row.Violation("versionId", "reference.missing");
            }

            if (row.Id<PatientId>("patientId") != version.Patient)
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }

            if (!OutputPurpose.TryParse(row.Text("purpose"), out _))
            {
                throw row.Violation("purpose", "value.invalid");
            }

            foreach (var field in new[] { "layoutVersion", "pageCount" })
            {
                if (row.Number32(field) < 1)
                {
                    throw row.Violation(field, "value.out_of_range");
                }
            }

            // 記録の種類によらず、刷れるのは医師だけ（7.4.1）。
            staffUses.Add((row, "printedBy", new PortableStaffUse(row.Id<StaffId>("printedBy"), At(row.Timestamp("printedAt")), Operation.PhysicianRecordWrite)));
        }

        var quoted = reader.Rows(VersionQuotation).Where(q => q.Text("sourceKind") == QuotationCodes.LabResult)
            .Select(q => (q.Uuid("versionId"), Report: q.NullableUuid("labReportId"))).ToHashSet();
        var links = reader.Rows(VersionPrintLabLink);
        var seen = new HashSet<(Guid Print, Guid Report)>();
        foreach (var row in links)
        {
            if (!prints.TryGetValue(row.Uuid("printId"), out var print))
            {
                throw row.Violation("printId", "reference.missing");
            }

            if (row.Id<PatientId>("patientId") != print.Id<PatientId>("patientId"))
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }

            if (!seen.Add((row.Uuid("printId"), row.Uuid("labReportId"))))
            {
                throw row.Violation("labReportId", "value.duplicate");
            }

            if (!quoted.Contains((print.Uuid("versionId"), row.Uuid("labReportId"))))
            {
                throw row.Violation("labReportId", PrintLinkNotQuotedRule);
            }
        }

        return new PrintsIn([.. prints.Values], links);
    }

    /// <summary>印刷を入れる（版の後。外部キーの向き）。</summary>
    private async Task InsertPrintsAsync(PrintsIn rows, CancellationToken cancellationToken)
    {
        foreach (var row in rows.Prints)
        {
            await Exec("""
                INSERT INTO records.record_version_print (id, tenant_id, version_id, record_id, patient_id, purpose, layout_version, page_count, printed_at, printed_by)
                VALUES (@id, @tenant, @version, @record, @patient, @purpose, @layout, @pages, @at, @by)
                """, cancellationToken, ("id", row.Uuid("id")), ("version", row.Uuid("versionId")), ("record", row.Uuid("recordId")), ("patient", row.Uuid("patientId")),
                ("purpose", row.Text("purpose")), ("layout", row.Number32("layoutVersion")), ("pages", row.Number32("pageCount")), ("at", row.Timestamp("printedAt")),
                ("by", row.Uuid("printedBy")));
        }

        foreach (var row in rows.Links)
        {
            await Exec("""
                INSERT INTO records.record_version_print_lab_link (tenant_id, print_id, patient_id, lab_report_id, lab_link_id) VALUES (@tenant, @print, @patient, @report, @link)
                """, cancellationToken, ("print", row.Uuid("printId")), ("patient", row.Uuid("patientId")), ("report", row.Uuid("labReportId")), ("link", row.Uuid("labLinkId")));
        }
    }
}
