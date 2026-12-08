using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Reception;

/// <summary>
/// 他のモジュール向けの予約の写し（docs/specs/appointments.md 4.2節、9.1節の対応表の左側）。標準 API（FhirApi）が使う。
/// 職員が書いた文（メモ・取消の理由の文・戻しの理由）と、作った職員・冪等キーは持たない。本体の外に出す範囲を最小にするため、
/// 使わない項目は口から渡さない（docs/specs/fhir-read-api.md 6.2・6.5節。appointments.md 4.2 の列挙から文の項目を外した）。
/// </summary>
public sealed record AppointmentSnapshot(
    AppointmentId AppointmentId,
    PatientId PatientId,
    AppointmentStatus Status,
    DateOnly ServiceDate,
    TimeOnly StartTime,
    int DurationMinutes,
    DepartmentId DepartmentId,
    string DepartmentCode,
    string DepartmentName,
    StaffId? AttendingPhysician,
    AppointmentKind Kind,
    AppointmentCancelReasonKind? CancelReasonKind,
    DateTimeOffset CreatedAt,
    int LastSequence,
    DateTimeOffset LastChangedAt);

/// <summary>
/// 標準 API（FhirApi）のための予約の読みの口（docs/specs/fhir-read-batch.md 4.2節、#415）。読み取りだけ。
/// 操作の権限も患者ごとの閲覧の記録も確かめない（医療機関の分離だけが効く）。呼ぶ側の FhirApi が、操作の権限・患者単位の認可・閲覧の記録を受け持つ。
/// まとめて読めるので、この型を参照してよい部品は FhirApi だけに構造の試験（T-S3）で限る。作業の単位のトランザクションの中で呼ぶ。
/// 範囲は診療日（日本時間）が fromDate 以後・toDate 以前（どちらも含む。null は限りなし）。並びは診療日・開始時刻の古い順、同じなら予約IDの順。
/// </summary>
public interface IStandardApiAppointmentReads
{
    /// <summary>1人の患者の予約。<paramref name="limit"/> 件を超えて読まない（超えたかは呼ぶ側が件数で判る）。別の医療機関の患者は空。</summary>
    Task<IReadOnlyList<AppointmentSnapshot>> ListForPatientAsync(PatientId patient, DateOnly? fromDate, DateOnly? toDate, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// 複数の患者の予約を、患者ごとに <paramref name="limitPerPatient"/> 件まで（患者ごとの件数で上限を判定するため）。
    /// 患者IDを鍵にした辞書で返す。予約のない患者・いまの医療機関にいない患者は辞書に入らない。
    /// </summary>
    Task<IReadOnlyDictionary<PatientId, IReadOnlyList<AppointmentSnapshot>>> ListForPatientsAsync(
        IReadOnlyCollection<PatientId> patients, DateOnly? fromDate, DateOnly? toDate, int limitPerPatient, CancellationToken cancellationToken);
}

/// <summary>
/// 標準 API（FhirApi）のための受付の読みの口（docs/specs/fhir-read-batch.md 4.2節、#415）。<see cref="IStandardApiAppointmentReads"/> と同じ決まり。
/// 取り消した受付も含める（状態 <see cref="EncounterStatus.Cancelled"/>。数えるかは呼ぶ側が決める。docs/specs/fhir-read-api.md 4.1節）。
/// 並びは受付の時刻の古い順、同じなら受付IDの順。
/// </summary>
public interface IStandardApiEncounterReads
{
    Task<IReadOnlyList<EncounterSummary>> ListForPatientAsync(PatientId patient, DateOnly? fromDate, DateOnly? toDate, int limit, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<PatientId, IReadOnlyList<EncounterSummary>>> ListForPatientsAsync(
        IReadOnlyCollection<PatientId> patients, DateOnly? fromDate, DateOnly? toDate, int limitPerPatient, CancellationToken cancellationToken);
}

/// <summary>
/// 標準 API のための予約・受付の読み。患者ごとの件数の上限は、まず範囲の中の件数を患者ごとに数え、上限以下の患者はまとめて1回で読み、
/// 上限を超える患者（めったにない）だけを1人ずつ上限まで読む（巨大な患者の行をすべて読み込まない）。並びは DB で決め、読んだ順を保つ。
/// </summary>
internal sealed class StandardApiReceptionReads(ReceptionDbContext db, IUnitOfWork unitOfWork) : IStandardApiAppointmentReads, IStandardApiEncounterReads
{
    // ---- 予約 ----

    async Task<IReadOnlyList<AppointmentSnapshot>> IStandardApiAppointmentReads.ListForPatientAsync(
        PatientId patient, DateOnly? fromDate, DateOnly? toDate, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        await unitOfWork.BeginAsync(cancellationToken);
        return await ReadAppointmentsAsync([patient], fromDate, toDate, limit, cancellationToken);
    }

    async Task<IReadOnlyDictionary<PatientId, IReadOnlyList<AppointmentSnapshot>>> IStandardApiAppointmentReads.ListForPatientsAsync(
        IReadOnlyCollection<PatientId> patients, DateOnly? fromDate, DateOnly? toDate, int limitPerPatient, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patients);
        ArgumentOutOfRangeException.ThrowIfLessThan(limitPerPatient, 1);
        var ids = patients.Distinct().ToList();
        var result = new Dictionary<PatientId, IReadOnlyList<AppointmentSnapshot>>();
        if (ids.Count == 0)
        {
            return result;
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var counts = await AppointmentQuery(ids, fromDate, toDate).GroupBy(x => x.A.PatientId).Select(g => new { Patient = g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        var within = counts.Where(c => c.Count <= limitPerPatient).Select(c => c.Patient).ToList();
        if (within.Count > 0)
        {
            foreach (var group in (await ReadAppointmentsAsync(within, fromDate, toDate, null, cancellationToken)).GroupBy(a => a.PatientId))
            {
                result[group.Key] = group.ToList();
            }
        }

        foreach (var over in counts.Where(c => c.Count > limitPerPatient).Select(c => c.Patient))
        {
            result[over] = await ReadAppointmentsAsync([over], fromDate, toDate, limitPerPatient, cancellationToken);
        }

        return result;
    }

    private IQueryable<AppointmentJoin> AppointmentQuery(List<PatientId> ids, DateOnly? fromDate, DateOnly? toDate)
    {
        var query = from a in db.Appointments.AsNoTracking()
                    join s in db.AppointmentStates.AsNoTracking() on a.Id equals s.AppointmentId
                    join e in db.AppointmentEvents.AsNoTracking() on new { Id = s.AppointmentId, Seq = s.LastSequence } equals new { Id = e.AppointmentId, Seq = e.Sequence }
                    join d in db.Departments.AsNoTracking() on e.DepartmentId equals d.Id
                    where ids.Contains(a.PatientId)
                    select new AppointmentJoin { A = a, Status = s.Status, E = e, Code = d.Code, Name = d.Name };
        if (fromDate is { } f)
        {
            query = query.Where(x => x.E.ServiceDate >= f);
        }

        if (toDate is { } t)
        {
            query = query.Where(x => x.E.ServiceDate <= t);
        }

        return query;
    }

    /// <summary>並びは患者ごとに、診療日・開始時刻の古い順、同じなら予約IDの順（DB の並び。.NET の Guid の並びと違うので、読んだ後に並べ替えない）。</summary>
    private async Task<List<AppointmentSnapshot>> ReadAppointmentsAsync(List<PatientId> ids, DateOnly? fromDate, DateOnly? toDate, int? limit, CancellationToken cancellationToken)
    {
        var ordered = AppointmentQuery(ids, fromDate, toDate).OrderBy(x => x.A.PatientId).ThenBy(x => x.E.ServiceDate).ThenBy(x => x.E.StartTime).ThenBy(x => x.A.Id);
        var rows = await (limit is { } n ? ordered.Take(n) : ordered).ToListAsync(cancellationToken);
        return rows.Select(x => new AppointmentSnapshot(
            x.A.Id,
            x.A.PatientId,
            ParseStatus(x.Status),
            x.E.ServiceDate,
            x.E.StartTime,
            x.E.DurationMinutes,
            x.E.DepartmentId,
            x.Code,
            x.Name,
            x.E.AttendingPhysician,
            AppointmentCodes.TryParseKind(x.E.Kind, out var kind) ? kind : throw new InvalidOperationException("予約の種類の符号が一覧にありません。"),
            x.Status == AppointmentCodes.Cancelled && AppointmentCodes.TryParseCancelReasonKind(x.E.CancelReasonKind, out var reason) ? reason : null,
            x.A.CreatedAt,
            x.E.Sequence,
            x.E.ChangedAt)).ToList();
    }

    private static AppointmentStatus ParseStatus(string code) => code switch
    {
        AppointmentCodes.Booked => AppointmentStatus.Booked,
        AppointmentCodes.Arrived => AppointmentStatus.Arrived,
        AppointmentCodes.Fulfilled => AppointmentStatus.Fulfilled,
        AppointmentCodes.NoShow => AppointmentStatus.NoShow,
        AppointmentCodes.Cancelled => AppointmentStatus.Cancelled,
        _ => throw new InvalidOperationException("予約の状態の符号が一覧にありません。"),
    };

    // ---- 受付 ----

    async Task<IReadOnlyList<EncounterSummary>> IStandardApiEncounterReads.ListForPatientAsync(
        PatientId patient, DateOnly? fromDate, DateOnly? toDate, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        await unitOfWork.BeginAsync(cancellationToken);
        return await ReadEncountersAsync([patient], fromDate, toDate, limit, cancellationToken);
    }

    async Task<IReadOnlyDictionary<PatientId, IReadOnlyList<EncounterSummary>>> IStandardApiEncounterReads.ListForPatientsAsync(
        IReadOnlyCollection<PatientId> patients, DateOnly? fromDate, DateOnly? toDate, int limitPerPatient, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patients);
        ArgumentOutOfRangeException.ThrowIfLessThan(limitPerPatient, 1);
        var ids = patients.Distinct().ToList();
        var result = new Dictionary<PatientId, IReadOnlyList<EncounterSummary>>();
        if (ids.Count == 0)
        {
            return result;
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var counts = await EncounterQuery(ids, fromDate, toDate).GroupBy(x => x.E.PatientId).Select(g => new { Patient = g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        var within = counts.Where(c => c.Count <= limitPerPatient).Select(c => c.Patient).ToList();
        if (within.Count > 0)
        {
            foreach (var group in (await ReadEncountersAsync(within, fromDate, toDate, null, cancellationToken)).GroupBy(e => e.PatientId))
            {
                result[group.Key] = group.ToList();
            }
        }

        foreach (var over in counts.Where(c => c.Count > limitPerPatient).Select(c => c.Patient))
        {
            result[over] = await ReadEncountersAsync([over], fromDate, toDate, limitPerPatient, cancellationToken);
        }

        return result;
    }

    private IQueryable<EncounterJoin> EncounterQuery(List<PatientId> ids, DateOnly? fromDate, DateOnly? toDate)
    {
        var query = from e in db.Encounters.AsNoTracking()
                    join s in db.States.AsNoTracking() on e.Id equals s.EncounterId
                    join d in db.Departments.AsNoTracking() on e.DepartmentId equals d.Id
                    where ids.Contains(e.PatientId)
                    select new EncounterJoin { E = e, Status = s.Status, Code = d.Code, Name = d.Name };
        if (fromDate is { } f)
        {
            query = query.Where(x => x.E.ServiceDate >= f);
        }

        if (toDate is { } t)
        {
            query = query.Where(x => x.E.ServiceDate <= t);
        }

        return query;
    }

    /// <summary>並びは患者ごとに、受付の時刻の古い順、同じなら受付IDの順（DB の並び）。</summary>
    private async Task<List<EncounterSummary>> ReadEncountersAsync(List<PatientId> ids, DateOnly? fromDate, DateOnly? toDate, int? limit, CancellationToken cancellationToken)
    {
        var ordered = EncounterQuery(ids, fromDate, toDate).OrderBy(x => x.E.PatientId).ThenBy(x => x.E.AcceptedAt).ThenBy(x => x.E.Id);
        var rows = await (limit is { } n ? ordered.Take(n) : ordered).ToListAsync(cancellationToken);
        return rows.Select(row => new EncounterSummary(row.E.Id, row.E.PatientId, row.E.ServiceDate, row.E.AcceptedAt, row.E.DepartmentId, row.Code, row.Name,
            row.E.AttendingPhysician, VisitKinds.Parse(row.E.VisitKind), EncounterStatusCodes.Parse(row.Status), row.E.AppointmentId)).ToList();
    }

    /// <summary>予約の読みの行（EF の問い合わせの射影。続けて条件・並びを足せるよう、名前のある型にする）。</summary>
    private sealed class AppointmentJoin
    {
        public required AppointmentRow A { get; init; }

        public required string Status { get; init; }

        public required AppointmentEventRow E { get; init; }

        public required string Code { get; init; }

        public required string Name { get; init; }
    }

    /// <summary>受付の読みの行。</summary>
    private sealed class EncounterJoin
    {
        public required EncounterRow E { get; init; }

        public required string Status { get; init; }

        public required string Code { get; init; }

        public required string Name { get; init; }
    }
}
