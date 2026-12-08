using Microsoft.EntityFrameworkCore;
using Npgsql;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Patients;

namespace Zero.Modules.Reception;

/// <summary>
/// 受付を作る公開の口（docs/specs/billing-link-m3.md 6.4.1。#429）。受付の作成の規則（同じ日・同じ診療科、同一人物の疑いの印、予約からの受付、冪等キー）は
/// Reception の中のこの1か所にある。受付の窓口（<c>POST /api/encounters</c>）と、レセコンの受付から作る口（BillingLink）が同じ処理を通る。
/// 呼ぶ側は、まだ何も書いていない段で <see cref="AuthorizeAsync"/> を呼び、得た印で、自分が始めたトランザクションの中から <see cref="CreateAsync"/> を呼ぶ。
/// </summary>
public interface IEncounterCreation
{
    /// <summary>
    /// 呼び出した職員が受付を作れるか（<c>appointment.manage</c>）を確かめる。<paramref name="caller"/> は呼ぶ側が認証済みの職員から取って渡す（要求の本文から取らない）。
    /// 持たなければ、拒否の記録を積んでコミットまで行い、null を返す（受付の窓口の 403 と同じ扱い）。<paramref name="caller"/> が今の要求の職員と違えば例外。
    /// </summary>
    Task<EncounterCreationGrant?> AuthorizeAsync(StaffId caller, CancellationToken cancellationToken);

    /// <summary>受付を作る。呼ぶ側が始めたトランザクションの中で呼ぶ。コミットも取り消しもしない（呼ぶ側が行う）。</summary>
    Task<EncounterCreationOutcome> CreateAsync(EncounterCreationGrant grant, EncounterCreationRequest request, CancellationToken cancellationToken);

    /// <summary>印の職員が同じ requestId で作った受付（ロックなしの読み）。なければ null。</summary>
    Task<CreatedEncounter?> FindCreatedAsync(EncounterCreationGrant grant, EncounterRequestId requestId, CancellationToken cancellationToken);
}

/// <summary>受付を作る要求の冪等キー（受付の窓口の requestId と同じ鍵。職員ごと）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(GuidIdentifierJsonConverter<EncounterRequestId>))]
public readonly record struct EncounterRequestId : IGuidIdentifier<EncounterRequestId>
{
    public EncounterRequestId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(EncounterRequestId));

    public Guid Value { get; }

    public static EncounterRequestId From(Guid value) => new(value);

    public override string ToString() => Value.ToString();
}

/// <summary>作った受付（冪等の確かめの読み）。</summary>
public sealed record CreatedEncounter(EncounterId Encounter, PatientId Patient, AppointmentId? Appointment);

/// <summary>
/// 受付を作ってよいと確かめた印（<see cref="IEncounterCreation.AuthorizeAsync"/> だけが作る。コンストラクタは internal）。
/// 確かめを省いて <see cref="IEncounterCreation.CreateAsync"/> を呼べないようにする。<see cref="ToString"/> は値を出さない。
/// </summary>
public sealed class EncounterCreationGrant
{
    internal EncounterCreationGrant(StaffId staff) => Staff = staff;

    internal StaffId Staff { get; }

    public override string ToString() => "EncounterCreationGrant(***)";
}

/// <summary>受付を作る要求。患者・診療科・担当医は、呼ぶ側が決めた値（BillingLink は対応から決め、本文から取らない）。</summary>
public sealed record EncounterCreationRequest(
    EncounterRequestId RequestId, PatientId Patient, DepartmentId Department, StaffId AttendingPhysician, VisitKind VisitKind,
    string? SameDayReason, bool IdentityLinkAcknowledged, AppointmentId? Appointment, bool RevertNoShow);

/// <summary>受付を作れなかった理由（受付の窓口の 400・404・409 の符号に当たる）。</summary>
public enum EncounterCreationRejection
{
    RequestIdReused,
    DepartmentUnavailable,
    PhysicianUnavailable,
    IdentityLinkAcknowledgementRequired,
    SameDayEncounterExists,
    AppointmentNotFound,
    AppointmentPatientMismatch,
    AppointmentNotToday,
    AppointmentNoShow,
    AppointmentAlreadyArrived,
    AppointmentCancelled,
}

/// <summary>受付を作った結果。</summary>
public abstract record EncounterCreationOutcome
{
    private protected EncounterCreationOutcome()
    {
    }

    /// <summary>受付を足した（監査も積んだ）。コミットは呼ぶ側。</summary>
    public sealed record Created(EncounterId Encounter, DateTimeOffset AcceptedAt) : EncounterCreationOutcome;

    /// <summary>同じ職員・同じ requestId・同じ中身の受付がすでにある（何も足していない）。</summary>
    public sealed record SameRequest(EncounterId Encounter) : EncounterCreationOutcome;

    /// <summary>
    /// requestId の一意制約に当たった（同じ requestId を同時に送った）。PostgreSQL では制約の違反でトランザクションが使えなくなるので、
    /// 呼ぶ側が取り消して1回だけやり直す（中で取り消すと、呼ぶ側が先に書いたものが黙って消えるため。6.4.1）。
    /// </summary>
    public sealed record RetryRequired : EncounterCreationOutcome;

    /// <summary>作成の規則に当たった。<paramref name="Extra"/> は窓口の応答に足す項目（同じ患者の情報だけ）。</summary>
    public sealed record Rejected(EncounterCreationRejection Reason, IReadOnlyDictionary<string, object?>? Extra) : EncounterCreationOutcome;
}

/// <summary>受付を作れなかった理由を、受付の窓口と同じ応答（符号・状態・本文の項目）にする（レセコンの受付から作る口が使う。6.4.1 の手順10）。</summary>
public static class EncounterCreationResults
{
    public static Microsoft.AspNetCore.Http.IResult ToResult(EncounterCreationOutcome.Rejected rejected, IReadOnlyDictionary<string, object?>? more = null) =>
        ReceptionEndpoints.RejectionResult(rejected, more);
}

/// <summary><see cref="IEncounterCreation"/> の実装。ロックの順：patient_day →（予約があれば）appointment_state → 監査の連鎖（appointments.md 6.6）。</summary>
internal sealed class EncounterCreation(
    EncounterStore store, IPatientDirectory patients, IStaffDirectory staff, IAuthorizationDenialLog denials, ICurrentUser user, Zero.Kernel.Data.IUnitOfWork unitOfWork)
    : IEncounterCreation
{
    public async Task<EncounterCreationGrant?> AuthorizeAsync(StaffId caller, CancellationToken cancellationToken)
    {
        EnsureCaller(caller);
        if (await staff.CanStaffPerformAsync(caller, Operation.AppointmentManage, cancellationToken))
        {
            await unitOfWork.RollbackAsync(cancellationToken); // 読みだけ。呼ぶ側はまだ何も書いていない
            return new EncounterCreationGrant(caller);
        }

        await unitOfWork.RollbackAsync(cancellationToken);
        await denials.RecordAsync(Operation.AppointmentManage.Id, cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
        return null;
    }

    public async Task<CreatedEncounter?> FindCreatedAsync(EncounterCreationGrant grant, EncounterRequestId requestId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(grant);
        EnsureCaller(grant.Staff);
        await unitOfWork.BeginAsync(cancellationToken);
        var row = await store.ByRequestIdAsync(grant.Staff, requestId.Value, cancellationToken);
        return row is null ? null : new CreatedEncounter(row.Id, row.PatientId, row.AppointmentId);
    }

    public Task<EncounterCreationOutcome> CreateAsync(EncounterCreationGrant grant, EncounterCreationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(grant);
        ArgumentNullException.ThrowIfNull(request);
        EnsureCaller(grant.Staff);
        return CreateCoreAsync(store, patients, staff, grant.Staff, request, cancellationToken);
    }

    /// <summary>今の要求の職員と違う職員の印・呼び出しは、取り違えとして止める（認可の確かめを二重にする。6.4.1）。</summary>
    private void EnsureCaller(StaffId caller)
    {
        if (user.StaffId != caller)
        {
            throw new InvalidOperationException("受付を作る職員が、今の要求の職員と違います。");
        }
    }

    /// <summary>
    /// 中の処理（受付の窓口と同じ順）：診療科・担当医 → patient_day のロック → 冪等キー → 予約 → 同一人物の疑いの印 → 同じ日・同じ診療科 → 受付を足す。
    /// 取り消し・コミットはしない。
    /// </summary>
    internal static async Task<EncounterCreationOutcome> CreateCoreAsync(
        EncounterStore store, IPatientDirectory patients, IStaffDirectory staff, StaffId acceptedBy, EncounterCreationRequest request, CancellationToken ct)
    {
        var (_, today) = await store.ClockAsync(ct);

        // 診療科（有効か）と担当医（有効な医師か）。窓口は先に確かめて 400 にしているので、ここはその間に無効にされたときの念のため。
        if (!await store.Db.Departments.AsNoTracking().AnyAsync(d => d.Id == request.Department && d.Active, ct))
        {
            return Reject(EncounterCreationRejection.DepartmentUnavailable);
        }

        if (!await staff.IsActivePhysicianAsync(request.AttendingPhysician, ct))
        {
            return Reject(EncounterCreationRejection.PhysicianUnavailable);
        }

        // 同じ患者・同じ日の受付の作成を1件ずつにする。冪等キーの確かめは、このロックの後に行う（6.0節）。
        await store.LockPatientDayAsync(request.Patient, today, ct);
        if (await store.ByRequestIdAsync(acceptedBy, request.RequestId.Value, ct) is { } existing)
        {
            var same = existing.PatientId == request.Patient
                && existing.AppointmentId == request.Appointment
                && existing.DepartmentId == request.Department
                && existing.AttendingPhysician == request.AttendingPhysician
                && existing.VisitKind == VisitKinds.Code(request.VisitKind)
                && string.Equals(existing.SameDayReason, request.SameDayReason, StringComparison.Ordinal);
            return same ? new EncounterCreationOutcome.SameRequest(existing.Id) : Reject(EncounterCreationRejection.RequestIdReused);
        }

        // 予約から作るとき（6.3節の2〜5）：予約のいまの状態の行をロックし（6.6節の順：patient_day → appointment_state）、
        // 予約があるか → 患者の照らし → 今日か → 状態、の順に確かめる。患者の照らしを先に置き、別の患者の画面に予約の状態や結び付いた受付を漏らさない。
        AppointmentStore.Locked? appointment = null;
        if (request.Appointment is { } appointmentId)
        {
            var (stop, locked) = await OpenAppointmentAsync(store.Appointments, appointmentId, request, today, ct);
            if (stop is not null)
            {
                return stop;
            }

            appointment = locked;
        }

        // 同一人物の疑いの印（REQ-103 の7）：印があれば、示されたうえで「この患者で受け付ける」と選んだときだけ作る。
        var banner = await patients.GetBannerAsync(request.Patient, ct) ?? throw new InvalidOperationException("ロックの下で患者が見えなくなりました。");
        var linked = banner.ActiveIdentityLinks;
        if (linked.Count > 0 && !request.IdentityLinkAcknowledged)
        {
            return Reject(EncounterCreationRejection.IdentityLinkAcknowledgementRequired, new Dictionary<string, object?>
            {
                ["linkedPatients"] = linked.Select(l => new { patientId = l.PatientId.Value, patientNumber = l.PatientNumber.ToString() }).ToList(),
            });
        }

        // 同じ日・同じ診療科の取り消されていない受付（REQ-103 の4）：理由がなければ知らせて止める。
        if (request.SameDayReason is null && await store.SameDayEncounterAsync(request.Patient, today, request.Department, ct) is { } sameDay)
        {
            return Reject(EncounterCreationRejection.SameDayEncounterExists, new Dictionary<string, object?>
            {
                ["existingEncounter"] = new { encounterId = sameDay.Id.Value, acceptedAt = sameDay.AcceptedAt },
            });
        }

        var encounter = new EncounterRow
        {
            Id = EncounterId.New(),
            PatientId = request.Patient,
            ServiceDate = today,
            AcceptedBy = acceptedBy,
            DepartmentId = request.Department,
            AttendingPhysician = request.AttendingPhysician,
            VisitKind = VisitKinds.Code(request.VisitKind),
            SameDayReason = request.SameDayReason,
            IdentityLinkAcknowledged = linked.Count > 0 && request.IdentityLinkAcknowledged, // 印がなければ false（5.1節）
            CreateRequestId = request.RequestId.Value,
            AppointmentId = request.Appointment,
        };
        try
        {
            var inserted = await store.InsertAsync(encounter, ct);
            if (appointment is not null)
            {
                // 6.3節の7：予約に出来事「来院」（この受付を指す）を足す。中身は前の行のまま。監査 appointment_status_changed も積む。
                await store.Appointments.AppendAsync(appointment, AppointmentCodes.Arrived, AppointmentCodes.Causes.Arrived,
                    AppointmentStore.Content.Of(appointment.Last), null, null, encounter.Id, ct);
            }

            return new EncounterCreationOutcome.Created(inserted.Id, inserted.AcceptedAt);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // 同じ requestId を別の患者で同時に送った（ロックの行が別々）。呼ぶ側が取り消して、同じ鍵の結果を読み直す（6.0節）。
            store.Db.ChangeTracker.Clear();
            return new EncounterCreationOutcome.RetryRequired();
        }
    }

    private static EncounterCreationOutcome.Rejected Reject(EncounterCreationRejection reason, IReadOnlyDictionary<string, object?>? extra = null) => new(reason, extra);

    /// <summary>
    /// 予約から受付を作る前の確かめ（appointments.md 6.3節の2〜5）。止めるときは理由を返す（呼ぶ側がトランザクションを取り消す）。
    /// 来院せずで revertNoShow があれば、出来事「来院せずを戻す」を足してから続ける（同じトランザクション。後で止まれば一緒に取り消される）。
    /// </summary>
    private static async Task<(EncounterCreationOutcome.Rejected? Stop, AppointmentStore.Locked? Locked)> OpenAppointmentAsync(
        AppointmentStore appointments, AppointmentId appointmentId, EncounterCreationRequest request, DateOnly today, CancellationToken ct)
    {
        var locked = await appointments.LockAsync(appointmentId, ct);
        if (locked is null)
        {
            return (Reject(EncounterCreationRejection.AppointmentNotFound), null);
        }

        if (locked.Appointment.PatientId != request.Patient)
        {
            // 予約の実際の患者・状態・結び付いた受付を本文に入れない（7.1節）。
            return (Reject(EncounterCreationRejection.AppointmentPatientMismatch), null);
        }

        if (locked.State.ServiceDate != today)
        {
            return (Reject(EncounterCreationRejection.AppointmentNotToday), null);
        }

        switch (locked.State.Status)
        {
            case AppointmentCodes.Booked:
                return (null, locked);
            case AppointmentCodes.NoShow when request.RevertNoShow:
                await appointments.AppendAsync(locked, AppointmentCodes.Booked, AppointmentCodes.Causes.NoShowReverted, AppointmentStore.Content.Of(locked.Last), null, null, ct);
                return (null, await appointments.LockAsync(appointmentId, ct));
            case AppointmentCodes.NoShow:
                return (Reject(EncounterCreationRejection.AppointmentNoShow), null);
            case AppointmentCodes.Arrived or AppointmentCodes.Fulfilled:
                // 同じ予約から2つ目の受付を作らない。結び付いた受付IDを返す（6.3節の5）。
                return (Reject(EncounterCreationRejection.AppointmentAlreadyArrived, new Dictionary<string, object?> { ["encounterId"] = locked.Last.EncounterId }), null);
            case AppointmentCodes.Cancelled:
                return (Reject(EncounterCreationRejection.AppointmentCancelled), null);
            default:
                throw new InvalidOperationException("予約の状態の符号が想定外です。");
        }
    }
}
