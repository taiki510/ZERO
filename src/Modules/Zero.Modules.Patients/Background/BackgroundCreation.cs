using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Audit;

namespace Zero.Modules.Patients.Background;

internal enum BackgroundCreateKind
{
    Created,
    Same,
    Reused,

    /// <summary>台帳の一意制約の違反。トランザクションは取り消し済みで、呼ぶ側がやり直す。</summary>
    Retry,
}

/// <summary>件の作成の結果。<see cref="Retry"/> 以外ではトランザクションは開いたまま（呼ぶ側がコミットか取り消しで終える）。</summary>
internal sealed record BackgroundCreateOutcome(BackgroundCreateKind Kind, BackgroundEntryVersionRow? Version = null, SectionEventRow? Ledger = null);

internal static partial class BackgroundEndpoints
{
    /// <summary>
    /// 件の作成の手順（patient-background.md 6.1節。HTTP の作成と <see cref="IPatientAllergyRecorder"/> で共通）。
    /// トランザクションが開いている前提で、コミットしない。
    /// </summary>
    internal static async Task<BackgroundCreateOutcome> CreateCoreAsync(
        PatientsDbContext db, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        PatientId id, string section, Guid requestId, BackgroundEntryVersionRow content, StaffId staff, CancellationToken ct)
    {
        if (await db.BackgroundEntries.AsNoTracking().SingleOrDefaultAsync(e => e.RequestId == requestId, ct) is { } existing)
        {
            return await SameCreateAsync(db, existing, id, section, content, staff, ct);
        }

        var head = await HeadAsync(db, id, section, ct);
        var entry = new BackgroundEntryRow { Id = Guid.NewGuid(), PatientId = id, Section = section, RequestId = requestId, CreatedBy = staff };
        content.Id = Guid.NewGuid();
        content.PatientId = id;
        content.EntryId = entry.Id;
        content.Version = 1;
        content.RecordedBy = staff;
        var ledger = NextEvent(id, section, head, SectionEventKind.EntryCreated, entry.Id, (head?.ActiveEntriesAfter ?? 0) + 1, null, staff);
        db.BackgroundEntries.Add(entry);
        AddVersion(db, content);
        db.SectionEvents.Add(ledger);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (UniqueViolationTable(ex) is { } table)
        {
            await unitOfWork.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            if (table == "background_entry:request_id")
            {
                // 同じ requestId が同時に届いた：先の件を、送り直しと同じ扱いで返す。
                await unitOfWork.BeginAsync(ct);
                var first = await db.BackgroundEntries.AsNoTracking().SingleAsync(e => e.RequestId == requestId, ct);
                return await SameCreateAsync(db, first, id, section, content, staff, ct);
            }

            return new BackgroundCreateOutcome(BackgroundCreateKind.Retry);
        }

        recorder.Record(new AuditEvent(AuditAction.PatientBackgroundEntryCreated, AuditOutcome.Succeeded)
        {
            Patient = entry.PatientId, Target = new AuditTarget(AuditTargetType.BackgroundEntry, AuditTargetId.From(entry.Id)),
        });
        return new BackgroundCreateOutcome(BackgroundCreateKind.Created, content, ledger);
    }

    /// <summary>同じ requestId の件がある：同じ職員・同じ患者・同じ分類・版1と同じ中身なら今の版、違えば識別子の使い回し（6.1節）。</summary>
    private static async Task<BackgroundCreateOutcome> SameCreateAsync(
        PatientsDbContext db, BackgroundEntryRow existing, PatientId patient, string section, BackgroundEntryVersionRow content, StaffId staff, CancellationToken ct)
    {
        var versions = await VersionsOfAsync(db, existing, ct);
        if (existing.PatientId == patient && existing.Section == section && existing.CreatedBy == staff && versions.Count > 0 && versions[0].SameContent(content))
        {
            return new BackgroundCreateOutcome(BackgroundCreateKind.Same, versions[^1]);
        }

        return new BackgroundCreateOutcome(BackgroundCreateKind.Reused);
    }
}
