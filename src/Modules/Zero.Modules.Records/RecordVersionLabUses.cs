using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Records;

/// <summary>
/// 結び付けの取消の知らせ（確認メモ 6.7 の unlinkNotices）に、検査結果を引用した記録の版と、刷った事実を添えるための口（documents.md 7.4.4、#550 の D）。
/// 知らせの相手と条件は呼ぶ側（Orders）が決めるので、ここは事実だけを返す（結び付けの番号・取消は Orders が持つ）。値・4欄・理由は返さない。
/// 読める範囲は要求の医療機関だけ。権限と閲覧の記録は呼ぶ側が行う。
/// </summary>
public interface IRecordVersionLabUses
{
    /// <summary>
    /// その患者の、その報告の値を引用した確定した版の全部（古い版・取消した記録・刷っていない版も）。書きかけの下書きは返さない（確定が止まり、書き手に印が出る）。
    /// </summary>
    Task<IReadOnlyList<RecordVersionLabUse>> ListAsync(IReadOnlyCollection<(PatientId Patient, LabReportRef Report)> reports, CancellationToken cancellationToken);

    /// <summary>その職員が記録の版を刷ったときに生きていた、引用の報告の結び付け（後で取り消されたものも）。</summary>
    Task<IReadOnlySet<LabResultLinkRef>> ListPrintedLinksAsync(StaffId staff, CancellationToken cancellationToken);
}

/// <summary>1つの報告の値を引用した、記録の確定した版1つ。</summary>
/// <param name="ServiceDate">版の診療の日時の、日本の日付。</param>
/// <param name="Quotations">その報告の値の引用ごとの、引用したときの結び付けと時刻。</param>
/// <param name="Prints">その報告を、生きた結び付けのものとして刷った印刷（取り消されたまま確かめて刷った印刷は入らない）。</param>
public sealed record RecordVersionLabUse(
    PatientId PatientId, LabReportRef ReportId, RecordId RecordId, RecordVersionId VersionId, int VersionNumber, string RecordType, DateOnly ServiceDate, StaffId FinalizedBy,
    bool IsCurrent, bool Voided, IReadOnlyList<RecordVersionLabQuotation> Quotations, IReadOnlyList<RecordVersionLabPrint> Prints);

public readonly record struct RecordVersionLabQuotation(LabResultLinkRef LinkId, DateTimeOffset QuotedAt);

/// <summary>1回の印刷：そのとき生きていた結び付け、目的（OutputPurpose の符号）、日（日本の日付）、刷った職員。</summary>
public readonly record struct RecordVersionLabPrint(LabResultLinkRef LinkId, string Purpose, DateOnly PrintedOn, StaffId PrintedBy);

internal sealed class RecordVersionLabUses(RecordsDbContext db, IUnitOfWork unitOfWork) : IRecordVersionLabUses
{
    public async Task<IReadOnlyList<RecordVersionLabUse>> ListAsync(
        IReadOnlyCollection<(PatientId Patient, LabReportRef Report)> reports, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reports);
        if (reports.Count == 0)
        {
            return [];
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var wanted = reports.ToHashSet();
        var patients = wanted.Select(r => r.Patient).Distinct().ToList();
        var reportIds = wanted.Select(r => (LabReportRef?)r.Report).Distinct().ToList();
        var quotations = (await db.VersionQuotations.AsNoTracking().Where(q => patients.Contains(q.PatientId) && reportIds.Contains(q.LabReportId))
                .Select(q => new { q.PatientId, q.VersionId, q.RecordId, q.LabReportId, q.LabLinkId, q.QuotedAt }).ToListAsync(cancellationToken))
            .Where(q => wanted.Contains((q.PatientId, q.LabReportId!.Value))).ToList();
        if (quotations.Count == 0)
        {
            return [];
        }

        var recordIds = quotations.Select(q => q.RecordId).Distinct().ToList();
        var versions = await db.Versions.AsNoTracking().Where(v => recordIds.Contains(v.RecordId))
            .Select(v => new { v.Id, v.RecordId, v.VersionNumber, v.ClinicalAt, v.FinalizedBy }).ToListAsync(cancellationToken);
        var byId = versions.ToDictionary(v => v.Id);
        var latest = versions.GroupBy(v => v.RecordId).ToDictionary(g => g.Key, g => g.Max(v => v.VersionNumber));
        var types = await db.Records.AsNoTracking().Where(r => recordIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.RecordType, cancellationToken);
        var voided = (await db.Voidings.AsNoTracking().Where(x => recordIds.Contains(x.RecordId)).Select(x => x.RecordId).ToListAsync(cancellationToken)).ToHashSet();
        var versionIds = quotations.Select(q => q.VersionId).Distinct().ToList();
        var prints = (await (from p in db.Prints.AsNoTracking()
                             join l in db.PrintLabLinks.AsNoTracking() on p.Id equals l.PrintId
                             where versionIds.Contains(p.VersionId)
                             select new { p.VersionId, l.LabReportId, l.LabLinkId, p.Purpose, p.PrintedAt, p.PrintedBy }).ToListAsync(cancellationToken))
            .ToLookup(p => (p.VersionId, p.LabReportId), p => new RecordVersionLabPrint(p.LabLinkId, p.Purpose, RecordStore.ServiceDateOf(p.PrintedAt), p.PrintedBy));
        return quotations.GroupBy(q => (q.PatientId, Report: q.LabReportId!.Value, q.VersionId))
            .Select(g =>
            {
                var version = byId[g.Key.VersionId];
                return new RecordVersionLabUse(
                    g.Key.PatientId, g.Key.Report, version.RecordId, version.Id, version.VersionNumber, types[version.RecordId], RecordStore.ServiceDateOf(version.ClinicalAt),
                    version.FinalizedBy, version.VersionNumber == latest[version.RecordId], voided.Contains(version.RecordId),
                    g.Select(q => new RecordVersionLabQuotation(q.LabLinkId!.Value, q.QuotedAt)).ToList(), prints[(version.Id, g.Key.Report)].ToList());
            })
            .OrderBy(u => u.ServiceDate).ThenBy(u => u.RecordId.Value).ThenBy(u => u.VersionNumber).ToList();
    }

    public async Task<IReadOnlySet<LabResultLinkRef>> ListPrintedLinksAsync(StaffId staff, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        return (await (from p in db.Prints.AsNoTracking()
                       join l in db.PrintLabLinks.AsNoTracking() on p.Id equals l.PrintId
                       where p.PrintedBy == staff
                       select l.LabLinkId).Distinct().ToListAsync(cancellationToken)).ToHashSet();
    }
}
