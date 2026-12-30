using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>
/// 受付の前後と「前回」の決め方（docs/specs/record-history.md 7.3・7.4）。順は（診療日、受付の時刻、受付の ID）の組で、比べるのはここだけにする
/// （SQL の並びと混ぜると、同じ時刻の受付で続きの位置がずれる）。
/// </summary>
internal static class PreviousVisits
{
    /// <summary>1回に返す受診の数【推測：4週ごとの受診で約1年半分】（7.2）。</summary>
    public const int PageSize = 20;

    /// <summary>a が b より前の受付なら負、後なら正。</summary>
    public static int Compare(EncounterSummary a, EncounterSummary b) =>
        (a.ServiceDate, a.AcceptedAt, a.EncounterId.Value).CompareTo((b.ServiceDate, b.AcceptedAt, b.EncounterId.Value));

    public static readonly Comparer<EncounterSummary> NewestFirst = Comparer<EncounterSummary>.Create((a, b) => Compare(b, a));

    /// <summary>
    /// 記録（処方）の「前回」：確定したものがある受付のうち、いちばん新しい診療日と、その日の確定したものがある受付のすべて。前回の受診の日より前で、選んだ日以後
    /// （なければ前の全部）の受付のうち、確定したものがなく取消か下書きだけがあるものを数える（7.4）。
    /// </summary>
    /// <param name="earlierDays">開いている受付の診療日より前の日の受付（取消を除く。新しい順）。</param>
    public static LastFinalized Find(
        IReadOnlyList<EncounterSummary> earlierDays, Func<EncounterSummary, bool> hasFinalized, Func<EncounterSummary, bool> hasCancelledOrDraft)
    {
        if (earlierDays.Count == 0)
        {
            return new LastFinalized(null, [], 0);
        }

        var visitDay = earlierDays[0].ServiceDate;
        var day = earlierDays.FirstOrDefault(hasFinalized)?.ServiceDate;
        return new LastFinalized(
            day,
            earlierDays.Where(e => e.ServiceDate == day && hasFinalized(e)).Select(e => e.EncounterId).ToList(),
            earlierDays.Count(e => e.ServiceDate < visitDay && (day is null || e.ServiceDate >= day) && !hasFinalized(e) && hasCancelledOrDraft(e)));
    }

    /// <summary>前回の記録（処方）の日と受付。当たる受付がなければ日が null。</summary>
    internal sealed record LastFinalized(DateOnly? ServiceDate, IReadOnlyList<EncounterId> Encounters, int Skipped);
}

/// <summary>
/// 診察画面の「本日と前回」「前回まで」のための読みの口（#1364、REQ-302 の1・3・5・6、REQ-704。docs/specs/record-history.md 7節）。開いている受付より前の受診を、
/// 受診ごとに、確定した今の版の記録と処方・取消の件数・下書きの書き手で返す。患者は受付から決め、要求からは受け取らない。どれが「前回」かもここだけで決める。
/// 読むだけで、記録・受付・処方を何も変えない。取消したもの・下書き・古い版の中身は返さない。
/// </summary>
internal static partial class RecordsEndpoints
{
    /// <summary>この口が処方を返せないときに omittedItemTypes に入れる種類の名前（過去の記録の一覧と同じ符号）。</summary>
    private const string PrescriptionItemType = "prescription";

    private sealed record VersionHead(RecordId RecordId, RecordVersionId Id, int VersionNumber, DateTimeOffset FinalizedAt);

    private sealed record DraftHead(RecordId RecordId, int VersionNumber, StaffId Author);

    /// <summary>受付の集まりの医師の記録と追記の、本文を除いた形。</summary>
    private sealed class RecordHeads(
        IReadOnlyList<ClinicalRecordRow> records, IReadOnlyList<VersionHead> versions, IReadOnlyList<DraftHead> drafts, IReadOnlySet<RecordId> voided)
    {
        private readonly ILookup<EncounterId?, ClinicalRecordRow> _soaps = records.Where(r => r.RecordType == RecordCodes.PhysicianSoap).ToLookup(r => r.EncounterId);
        private readonly ILookup<RecordId?, ClinicalRecordRow> _addenda = records.Where(r => r.AddendumOfRecordId is not null).ToLookup(r => r.AddendumOfRecordId);
        private readonly ILookup<RecordId, VersionHead> _versions = versions.ToLookup(v => v.RecordId);
        private readonly ILookup<RecordId, DraftHead> _drafts = drafts.ToLookup(d => d.RecordId);

        public IEnumerable<ClinicalRecordRow> Soaps(EncounterId encounter) => _soaps[encounter];

        /// <summary>確定した追記（最初に確定した順）。取消したものを含む。</summary>
        public IEnumerable<ClinicalRecordRow> FinalizedAddenda(RecordId original) =>
            _addenda[original].Where(a => _versions[a.Id].Any()).OrderBy(a => _versions[a.Id].Min(v => v.FinalizedAt)).ThenBy(a => a.Id.Value);

        /// <summary>今の確定した版。確定していない・取消した記録は null（下書きと取消の両方に出たときは、後に読んだ取消を採る。7.5）。</summary>
        public VersionHead? Current(RecordId record) => IsVoided(record) ? null : _versions[record].MaxBy(v => v.VersionNumber);

        public bool IsVoided(RecordId record) => voided.Contains(record);

        /// <summary>まだ一度も確定していない記録の下書き（下書きと今の版の両方に出たら、確定した方を採る）。</summary>
        public IEnumerable<StaffId> UnfinalizedDraftAuthors(RecordId record) =>
            IsVoided(record) || _versions[record].Any() ? [] : _drafts[record].Select(d => d.Author);

        /// <summary>今の版に対する訂正の下書き。</summary>
        public DraftHead? Correction(VersionHead current) => _drafts[current.RecordId].FirstOrDefault(d => d.VersionNumber > current.VersionNumber);

        public bool HasCurrent(EncounterId encounter) => Soaps(encounter).Any(r => Current(r.Id) is not null);

        public bool HasVoidedOrDraft(EncounterId encounter) => Soaps(encounter).Any(r => IsVoided(r.Id) || UnfinalizedDraftAuthors(r.Id).Any());
    }

    private static async Task<IResult> PreviousVisitsAsync(
        EncounterId encounterId, string? accessReason, string? before, RecordStore store, QuotationStore quotations, IEncounterDirectory encounters,
        IVisitPrescriptions prescriptions, IStaffDirectory staffDirectory, IPatientAccessAudit access, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var now = await store.NowAsync(ct);
        var opened = await encounters.GetAsync(encounterId, ct);
        if (opened is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        // 続きの位置：同じ患者の、この受付より前の受付だけ。どれが違うかは返さない（7.3・7.7）。患者の情報を返さないので、閲覧の記録は残さない。
        EncounterSummary? position = null;
        if (before is not null)
        {
            position = EncounterId.TryParse(before, out var id) ? await encounters.GetAsync(id, ct) : null;
            if (position is null || position.PatientId != opened.PatientId || PreviousVisits.Compare(position, opened) >= 0)
            {
                await unitOfWork.RollbackAsync(ct);
                return HistoryInvalid("before", "続きの位置の指定が正しくありません");
            }
        }

        // 患者の情報を返すので、読む前に閲覧の記録を積む。受付が今日かは、同じ画面の受付ごとの読みと同じくパスの受付で決める（7.6 の4）。
        var patient = opened.PatientId;
        var isToday = opened.ServiceDate == RecordStore.ServiceDateOf(now);
        switch (await access.OpenAsync(patient, isToday && opened.Status != EncounterStatus.Cancelled, accessReason,
                    new AuditTarget(AuditTargetType.PatientRecordHistory, AuditTargetId.From(patient.Value)), ct))
        {
            case PatientOpenDecision.ReasonRequired:
                return Problem(StatusCodes.Status403Forbidden, "access-reason-required", "開く理由を選んでください");
            case PatientOpenDecision.InvalidReason:
                await unitOfWork.RollbackAsync(ct);
                return HistoryInvalid("accessReason", "開く理由の指定が正しくありません");
        }

        // 受付は1回だけ読み、前・後・前回・続きをそこから決める（別々に読むと、間の取消で食い違う。7.3）。
        var all = await encounters.ListOfPatientAsync(patient, DateOnly.MinValue, DateOnly.MaxValue, ct);
        if (all.Any(e => e.PatientId != patient))
        {
            throw new InvalidOperationException("受付の口が別の患者の受付を返しました。");
        }

        var from = position ?? opened;
        var earlier = all.Where(e => PreviousVisits.Compare(e, from) < 0).Order(PreviousVisits.NewestFirst).ToList();
        var page = earlier.Take(PreviousVisits.PageSize).ToList();

        // 前回を探すため、最初の読みでは前の受付の全部の状態を読む（中身は返す受診の分だけ）。続きの読みでは前回を決め直さない。
        var scope = (position is null ? earlier : page).Select(e => e.EncounterId).ToList();
        var canReadPrescriptions = await prescriptions.CanReadAsync(ct);
        var records = await RecordHeadsAsync(store, patient, scope, ct);
        var states = canReadPrescriptions ? await PrescriptionStatesAsync(prescriptions, patient, scope, ct) : null;

        object? previous = null;
        var referenced = new List<EncounterSummary>();
        if (position is null)
        {
            var earlierDays = earlier.Where(e => e.ServiceDate < opened.ServiceDate).ToList();
            var visitDay = earlierDays.Count == 0 ? (DateOnly?)null : earlierDays[0].ServiceDate;
            var visitIds = earlierDays.Where(e => e.ServiceDate == visitDay).Select(e => e.EncounterId).ToList();
            var lastRecords = PreviousVisits.Find(earlierDays, e => records.HasCurrent(e.EncounterId), e => records.HasVoidedOrDraft(e.EncounterId));
            var lastPrescriptions = states is null
                ? null
                : PreviousVisits.Find(
                    earlierDays, e => states.TryGetValue(e.EncounterId, out var s) && s.CurrentVersions.Count > 0,
                    e => states.TryGetValue(e.EncounterId, out var s) && (s.CancelledCount > 0 || s.DraftAuthors.Count > 0));
            previous = new
            {
                visit = new { serviceDate = Day(visitDay), encounterIds = visitIds.Select(e => e.Value).ToList() },
                records = LastJson(lastRecords),
                prescriptions = lastPrescriptions is null ? null : LastJson(lastPrescriptions),
            };
            var pointed = visitIds.Concat(lastRecords.Encounters).Concat(lastPrescriptions?.Encounters ?? []).ToHashSet();
            referenced = earlier.Skip(page.Count).Where(e => pointed.Contains(e.EncounterId)).ToList();
        }

        var json = await VisitRowsAsync(patient, [.. page, .. referenced], records, states, store, quotations, prescriptions, staffDirectory, ct);
        await unitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから患者の情報を返す（ADR-0012）
        return Results.Ok(new
        {
            encounterId = opened.EncounterId.Value,
            patientId = patient.Value,
            serviceDate = Day(opened.ServiceDate),
            serviceDateIsToday = isToday,
            readAt = now,
            hasLaterVisits = all.Any(e => PreviousVisits.Compare(e, opened) > 0),
            omittedItemTypes = canReadPrescriptions ? Array.Empty<string>() : [PrescriptionItemType],
            previous,
            visits = page.Select(e => json[e.EncounterId]).ToList(),
            referencedVisits = referenced.Select(e => json[e.EncounterId]).ToList(),
            nextBefore = earlier.Count > page.Count ? page[^1].EncounterId.Value : (Guid?)null,
        });

        static object LastJson(PreviousVisits.LastFinalized last) => new
        {
            serviceDate = Day(last.ServiceDate), encounterIds = last.Encounters.Select(e => e.Value).ToList(), skippedEncounterCount = last.Skipped,
        };
    }

    private static string? Day(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// 受付の集まりの医師の記録と追記を、本文なしで読む。照会は「下書き → 版 → 取消」の順（7.5）：照会ごとに見える時点が違うので、版を先に読むと、間に確定した記録が
    /// どちらにも出ず「記録なし」になり、訂正が間に確定すると古い版が訂正中の印なしで出る。記録の行は変わらないので最後に読む（先に読むと、後の照会の記録が見つからない）。
    /// </summary>
    private static async Task<RecordHeads> RecordHeadsAsync(RecordStore store, PatientId patient, List<EncounterId> encounters, CancellationToken ct)
    {
        if (encounters.Count == 0)
        {
            return new RecordHeads([], [], [], new HashSet<RecordId>());
        }

        var ids = encounters.Select(e => (EncounterId?)e).ToList();
        var mine = store.Db.Records.AsNoTracking().Where(r => r.PatientId == patient && ids.Contains(r.EncounterId)
            && (r.RecordType == RecordCodes.PhysicianSoap || r.RecordType == RecordCodes.PhysicianAddendum));
        var drafts = await (from r in mine
                            join d in store.LiveDrafts on r.Id equals d.RecordId
                            select new DraftHead(d.RecordId, d.VersionNumber, d.Author)).ToListAsync(ct);
        var versions = await (from r in mine
                              join v in store.Db.Versions.AsNoTracking() on r.Id equals v.RecordId
                              select new VersionHead(v.RecordId, v.Id, v.VersionNumber, v.FinalizedAt)).ToListAsync(ct);
        var voided = await (from r in mine
                            join x in store.Db.Voidings.AsNoTracking() on r.Id equals x.RecordId
                            select x.RecordId).ToListAsync(ct);
        var records = await mine.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(ct); // 受付ごとの記録の一覧と同じ順
        return new RecordHeads(records, versions, drafts, voided.ToHashSet());
    }

    /// <summary>受付の集まりの処方の状態。口が頼んでいない受付を返したら、応答全体を返さない（別の患者の処方を混ぜない。7.7）。</summary>
    private static async Task<IReadOnlyDictionary<EncounterId, VisitPrescriptionState>> PrescriptionStatesAsync(
        IVisitPrescriptions prescriptions, PatientId patient, List<EncounterId> encounters, CancellationToken ct)
    {
        var states = await prescriptions.StatesAsync(patient, encounters, ct);
        if (states.Any(s => !encounters.Contains(s.Encounter)))
        {
            throw new InvalidOperationException("処方の口が、頼んでいない受付の処方を返しました。");
        }

        return states.ToDictionary(s => s.Encounter);
    }

    /// <summary>返す受診の行（7.2）。記録・追記の本文、引用、処方の中身は、返す受診の分だけをまとめて読む（受診の数で照会を増やさない）。</summary>
    private static async Task<IReadOnlyDictionary<EncounterId, object>> VisitRowsAsync(
        PatientId patient, IReadOnlyList<EncounterSummary> visits, RecordHeads records, IReadOnlyDictionary<EncounterId, VisitPrescriptionState>? states,
        RecordStore store, QuotationStore quotations, IVisitPrescriptions prescriptions, IStaffDirectory staffDirectory, CancellationToken ct)
    {
        var shown = visits.SelectMany(e => records.Soaps(e.EncounterId)).Where(r => records.Current(r.Id) is not null)
            .SelectMany(r => records.FinalizedAddenda(r.Id).Prepend(r)).Select(r => records.Current(r.Id)).OfType<VersionHead>().Select(v => v.Id).ToList();
        var versions = await store.Db.Versions.AsNoTracking().Where(v => v.PatientId == patient && shown.Contains(v.Id)).ToDictionaryAsync(v => v.Id, ct);
        var quoted = await quotations.ViewAsync(patient, shown, [], ct);

        var visitIds = visits.Select(e => e.EncounterId).ToHashSet();
        var wanted = (states?.Values ?? []).Where(s => visitIds.Contains(s.Encounter)).SelectMany(s => s.CurrentVersions.Select(v => (Version: v, s.Encounter)))
            .ToDictionary(x => x.Version, x => x.Encounter);
        var items = wanted.Count == 0 ? [] : await prescriptions.ContentsAsync(patient, wanted.Keys, ct);
        if (items.Any(i => i.Patient != patient || !wanted.TryGetValue(i.Version, out var encounter) || encounter != i.Encounter) || items.Count != wanted.Count)
        {
            // 別の患者・別の受付のもの、頼んだ版が欠けたもの。一部だけを返すと「処方なし」と読まれるので、全体を返さない（7.7・7.8）。
            throw new InvalidOperationException("処方の口が、頼んだ患者・受付・版と違うものを返しました。");
        }

        var contents = items.ToDictionary(i => i.Version);
        var names = await StaffRefsAsync(
            staffDirectory,
            visits.Select(e => e.AttendingPhysician).Concat(versions.Values.SelectMany(v => new[] { v.Author, v.FinalizedBy })).Concat(quoted.Staff)
                .Concat(visits.SelectMany(e => records.Soaps(e.EncounterId)).SelectMany(r => records.FinalizedAddenda(r.Id).Prepend(r))
                    .SelectMany(r => records.UnfinalizedDraftAuthors(r.Id).Concat(records.Current(r.Id) is { } v && records.Correction(v) is { } d ? [d.Author] : [])))
                .Concat((states?.Values ?? []).Where(s => visitIds.Contains(s.Encounter)).SelectMany(s => s.DraftAuthors.Concat(s.CorrectionsInProgress.Values.Select(c => c.Author)))),
            ct);

        var staff = store.CurrentStaff;
        object Draft(StaffId author) => new { author = names(author), mine = author == staff };
        object? Correction(VersionHead current) =>
            records.Correction(current) is { } d ? new { author = names(d.Author), versionNumber = d.VersionNumber } : null;

        object AddendumRow(ClinicalRecordRow addendum, VersionHead current)
        {
            var version = versions[current.Id];
            var row = AddendumJson(addendum, version, voiding: null, names, staff);
            row.Remove("voiding"); // 取消した追記は返さない（件数だけ）
            row["patientId"] = version.PatientId.Value;
            row["quotations"] = quoted.OfVersion(version.Id, addendum.EncounterId, names);
            row["correctionInProgress"] = Correction(current);
            return row;
        }

        object RecordRow(ClinicalRecordRow record, VersionHead current)
        {
            var version = versions[current.Id];
            var addenda = records.FinalizedAddenda(record.Id).ToList();
            return new
            {
                patientId = version.PatientId.Value,
                encounterId = record.EncounterId!.Value.Value,
                recordId = record.Id.Value,
                versionId = version.Id.Value,
                versionNumber = version.VersionNumber,
                clinicalAt = version.ClinicalAt,
                author = names(version.Author),
                finalizedAt = version.FinalizedAt,
                finalizedBy = names(version.FinalizedBy),
                subjective = version.Subjective,
                objective = version.Objective,
                assessment = version.Assessment,
                plan = version.Plan,
                quotations = quoted.OfVersion(version.Id, record.EncounterId, names),
                rewriteOf = record.RewriteOfRecordId is { } source ? new { recordId = source.Value } : null, // 写した元の患者は返さない
                correctionInProgress = Correction(current),
                addenda = addenda.Select(a => records.Current(a.Id) is { } v ? AddendumRow(a, v) : null).OfType<object>().ToList(),
                voidedAddendumCount = addenda.Count(a => records.IsVoided(a.Id)),
            };
        }

        object PrescriptionRow(VisitPrescriptionState state, PrescriptionVersionRef version) =>
            new Dictionary<string, object?>(contents[version].Row, StringComparer.Ordinal)
            {
                ["correctionInProgress"] = state.CorrectionsInProgress.TryGetValue(version, out var c) ? new { author = names(c.Author), versionNumber = c.VersionNumber } : null,
            };

        return visits.ToDictionary(e => e.EncounterId, e =>
        {
            var soaps = records.Soaps(e.EncounterId).ToList();
            var rx = states is null ? null : states.TryGetValue(e.EncounterId, out var s) ? s : new VisitPrescriptionState(
                e.EncounterId, [], 0, [], new Dictionary<PrescriptionVersionRef, VisitPrescriptionCorrection>());
            return (object)new
            {
                encounterId = e.EncounterId.Value,
                patientId = e.PatientId.Value,
                serviceDate = Day(e.ServiceDate),
                acceptedAt = e.AcceptedAt,
                department = new { id = e.DepartmentId.Value, code = e.DepartmentCode, name = e.DepartmentName },
                attendingPhysician = names(e.AttendingPhysician),
                visitKind = e.VisitKind == VisitKind.First ? "first" : "return",
                records = soaps.Select(r => records.Current(r.Id) is { } v ? RecordRow(r, v) : null).OfType<object>().ToList(),
                voidedRecordCount = soaps.Count(r => records.IsVoided(r.Id)),
                recordDrafts = soaps.SelectMany(r => records.UnfinalizedDraftAuthors(r.Id)).Select(Draft).ToList(),
                prescriptions = rx?.CurrentVersions.Select(v => PrescriptionRow(rx, v)).ToList(),
                cancelledPrescriptionCount = rx?.CancelledCount,
                prescriptionDrafts = rx?.DraftAuthors.Select(Draft).ToList(),
            };
        });
    }
}
