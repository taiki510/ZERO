using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Reception;

/// <summary>
/// 他のモジュール向けの予約の写し（docs/specs/appointments.md 4.2節、9.1節の対応表の左側）。#308 の FHIR の口が使う。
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
/// 予約を読む公開の口（読み取りだけ。appointments.md 4.2節）。操作の権限も患者ごとの閲覧の記録も確かめない（医療機関の分離だけが効く）。
/// 呼ぶ側（#308 の FHIR の口）が、操作の権限・患者単位の認可・閲覧の記録を受け持つ。作業の単位のトランザクションの中で呼ぶ。
/// </summary>
public interface IAppointmentDirectory
{
    /// <summary>
    /// 患者の予約のうち、診療日（日本時間）が <paramref name="fromDate"/> 以後・<paramref name="toDate"/> 以前（どちらも含む。null は限りなし）のもの。
    /// 並びは診療日・開始時刻の古い順、同じなら予約IDの順。<paramref name="limit"/> 件を超えて読まない（超えたかは呼ぶ側が件数で判る）。
    /// 別の医療機関の患者は空。
    /// </summary>
    Task<IReadOnlyList<AppointmentSnapshot>> ListForPatientAsync(PatientId patient, DateOnly? fromDate, DateOnly? toDate, int limit, CancellationToken cancellationToken);
}

internal sealed class AppointmentDirectory(ReceptionDbContext db, IUnitOfWork unitOfWork) : IAppointmentDirectory
{
    public async Task<IReadOnlyList<AppointmentSnapshot>> ListForPatientAsync(PatientId patient, DateOnly? fromDate, DateOnly? toDate, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        await unitOfWork.BeginAsync(cancellationToken);
        var query = from a in db.Appointments.AsNoTracking()
                    join s in db.AppointmentStates.AsNoTracking() on a.Id equals s.AppointmentId
                    join e in db.AppointmentEvents.AsNoTracking() on new { Id = s.AppointmentId, Seq = s.LastSequence } equals new { Id = e.AppointmentId, Seq = e.Sequence }
                    join d in db.Departments.AsNoTracking() on e.DepartmentId equals d.Id
                    where a.PatientId == patient
                    select new { a, s.Status, e, d.Code, d.Name };
        if (fromDate is { } f)
        {
            query = query.Where(x => x.e.ServiceDate >= f);
        }

        if (toDate is { } t)
        {
            query = query.Where(x => x.e.ServiceDate <= t);
        }

        var rows = await query.OrderBy(x => x.e.ServiceDate).ThenBy(x => x.e.StartTime).ThenBy(x => x.a.Id).Take(limit).ToListAsync(cancellationToken);
        return rows.Select(x => new AppointmentSnapshot(
            x.a.Id,
            x.a.PatientId,
            ParseStatus(x.Status),
            x.e.ServiceDate,
            x.e.StartTime,
            x.e.DurationMinutes,
            x.e.DepartmentId,
            x.Code,
            x.Name,
            x.e.AttendingPhysician,
            AppointmentCodes.TryParseKind(x.e.Kind, out var kind) ? kind : throw new InvalidOperationException("予約の種類の符号が一覧にありません。"),
            x.Status == AppointmentCodes.Cancelled && AppointmentCodes.TryParseCancelReasonKind(x.e.CancelReasonKind, out var reason) ? reason : null,
            x.a.CreatedAt,
            x.e.Sequence,
            x.e.ChangedAt)).ToList();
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
}
