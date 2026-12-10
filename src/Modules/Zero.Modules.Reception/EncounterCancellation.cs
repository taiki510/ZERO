using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Audit;

namespace Zero.Modules.Reception;

/// <summary>
/// 受付の取消のレセコンの側の状態（docs/specs/billing-link-m3.md 12.6。#431）。Reception が定め、BillingLink が実装する（台帳を読むだけ。ロックを取らない）。
/// 登録がなければ起動を止める（なければ「レセコンに何もない」と読んで取り消させてしまうため）。受付の行のロックの下、作業の単位のトランザクションの中で呼ぶ。
/// </summary>
public interface IEncounterReceiptCancellationCheck
{
    Task<EncounterReceiptCancellationAnswer> CheckAsync(EncounterId encounter, CancellationToken cancellationToken);
}

/// <summary>
/// <see cref="IEncounterReceiptCancellationCheck"/> の答え（12.6 の表）。2つ以上当たれば、Unsettled → MedicalDataLive → ZeroOwnedLive → ReceiptVisitConflict →
/// ReceiptSystemOwned → None の順に先のものを返す。
/// </summary>
public enum EncounterReceiptCancellationAnswer
{
    /// <summary>レセコンに何もない（今のとおり取り消す）。</summary>
    None,

    /// <summary>receipt_system の結び付けがある。取り消し、レセコンの側で取り消すよう示す。</summary>
    ReceiptSystemOwned,

    /// <summary>zero の結び付けがあり、レセコンの受付の取消が済んでいない（409 receipt-visit-cancellation-required）。</summary>
    ZeroOwnedLive,

    /// <summary>中途データがレセコンにある・ありうる（409 medical-data-deletion-required）。</summary>
    MedicalDataLive,

    /// <summary>来院・取消の送信の結果が分からない・送信中（409 billing-state-unsettled）。</summary>
    Unsettled,

    /// <summary>zero の来院の送信が「相違」（レセコンに同じ鍵の別の受付がある。409 receipt-visit-conflict。#431 の臨床安全の推奨3）。</summary>
    ReceiptVisitConflict,
}

/// <summary>
/// 受付を取り消す公開の口（billing-link-m3.md 12.6 の「取消の権限の印」。#431）。受付の取消の規則（記録・処方の有無、取消の遷移、予約の戻し）は
/// Reception の中のこの1か所にあり、受付の取消の口（<c>POST /api/encounters/{id}/cancel</c>）と、BillingLink のレセコンの受付の取消（結果のトランザクション2）が同じ処理を通る。
/// 呼ぶ側は、まだ何も書いていない段で <see cref="AuthorizeAsync"/> を呼び、得た印で、受付の行をロックしたトランザクションの中から残りを呼ぶ。
/// </summary>
public interface IEncounterCancellation
{
    /// <summary>
    /// 呼び出した職員が受付を取り消せるか（<c>appointment.manage</c>）。<paramref name="caller"/> は認証済みの職員から取った値だけを渡す（本文から取らない）。
    /// 持たなければ拒否の記録だけをそれだけのトランザクションでコミットし、null を返す。<paramref name="caller"/> が今の要求の職員と違えば例外。
    /// </summary>
    Task<EncounterCancellationGrant?> AuthorizeAsync(StaffId caller, CancellationToken cancellationToken);

    /// <summary>
    /// 取り消せるか（記録・処方の有無と、すでに取消・会計済みでないこと）を確かめる。書き込まない。呼ぶ側が同じトランザクションで受付の行をロックしていることが前提
    /// （受付の行を取り直さない）。取り消せれば null。
    /// </summary>
    Task<EncounterCancellationRefusal?> CanCancelLockedAsync(EncounterCancellationGrant grant, EncounterId encounter, PatientId patient, CancellationToken cancellationToken);

    /// <summary>
    /// 受付を取り消す（取消の遷移・監査・予約の戻し）。記録・処方の有無を確かめ直す。コミットも取り消しもしない（呼ぶ側が行う）。
    /// 取消の職員として記録するのは印の職員。<paramref name="reason"/> は <see cref="EncounterCancellationReasons.TryNormalize"/> を通した値。
    /// </summary>
    Task<EncounterCancellationOutcome> CancelLockedAsync(EncounterCancellationGrant grant, EncounterId encounter, PatientId patient, string reason, CancellationToken cancellationToken);
}

/// <summary>
/// 受付を取り消してよいと確かめた印（<see cref="IEncounterCancellation.AuthorizeAsync"/> だけが作る。コンストラクタは internal）。
/// 確かめを省いて取消の口を呼べないようにする。<see cref="ToString"/> は値を出さない。
/// </summary>
public sealed class EncounterCancellationGrant
{
    internal EncounterCancellationGrant(StaffId staff) => Staff = staff;

    internal StaffId Staff { get; }

    public override string ToString() => "EncounterCancellationGrant(***)";
}

/// <summary>受付を取り消せない理由。</summary>
public enum EncounterCancellationRefusal
{
    /// <summary>受付が見えない（存在しない・別の医療機関）。</summary>
    NotFound,

    /// <summary>受付の患者が違う。</summary>
    PatientMismatch,

    /// <summary>すでに取消。</summary>
    AlreadyCancelled,

    /// <summary>生きている記録・処方がある（409 encounter-has-records）。</summary>
    HasRecords,

    /// <summary>会計済み（409 encounter-settled。記録をすべて取消しても取り消さない。戻すのは M3-16 の手での戻し。billing-link-m3.md 14.3）。</summary>
    Settled,
}

/// <summary>受付の取消の結果。</summary>
public abstract record EncounterCancellationOutcome
{
    private protected EncounterCancellationOutcome()
    {
    }

    /// <summary>取り消した（予約から作った受付なら、予約済みに戻した予約）。</summary>
    public sealed record Cancelled(AppointmentId? RestoredAppointment) : EncounterCancellationOutcome;

    /// <summary>取り消さなかった。</summary>
    public sealed record Refused(EncounterCancellationRefusal Reason) : EncounterCancellationOutcome;
}

/// <summary>受付の取消の理由の検査（受付の取消の口と同じ決まり：前後の空白を除いて1〜200文字、NUL を含まない）。</summary>
public static class EncounterCancellationReasons
{
    public const int MaxLength = 200;

    public static bool TryNormalize(string? text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? reason)
    {
        var trimmed = text?.Trim();
        reason = string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxLength || trimmed.Contains('\0', StringComparison.Ordinal) ? null : trimmed;
        return reason is not null;
    }
}

/// <summary><see cref="IEncounterCancellation"/> の実装。中の処理は受付の取消の口と同じ（<see cref="CancelCoreAsync"/>）。</summary>
internal sealed class EncounterCancellation(
    EncounterStore store, IEnumerable<IEncounterRecordPresence> records, IStaffDirectory staff, IAuthorizationDenialLog denials, ICurrentUser user,
    IAuditRecorder recorder, Zero.Kernel.Data.IUnitOfWork unitOfWork) : IEncounterCancellation
{
    public async Task<EncounterCancellationGrant?> AuthorizeAsync(StaffId caller, CancellationToken cancellationToken)
    {
        EnsureCaller(caller);
        if (await staff.CanStaffPerformAsync(caller, Operation.AppointmentManage, cancellationToken))
        {
            await unitOfWork.RollbackAsync(cancellationToken); // 読みだけ。呼ぶ側はまだ何も書いていない
            return new EncounterCancellationGrant(caller);
        }

        await unitOfWork.RollbackAsync(cancellationToken);
        await denials.RecordAsync(Operation.AppointmentManage.Id, cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
        return null;
    }

    public async Task<EncounterCancellationRefusal?> CanCancelLockedAsync(EncounterCancellationGrant grant, EncounterId encounter, PatientId patient, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(grant);
        EnsureCaller(grant.Staff);
        var rows = await store.LockRowsAsync(encounter, cancellationToken); // 同じトランザクションで取り直す（待たない）
        if (rows is not { } r)
        {
            return EncounterCancellationRefusal.NotFound;
        }

        if (r.Encounter.PatientId != patient)
        {
            return EncounterCancellationRefusal.PatientMismatch;
        }

        if (EncounterStatusCodes.Parse(r.State.Status) == EncounterStatus.Cancelled)
        {
            return EncounterCancellationRefusal.AlreadyCancelled;
        }

        if (EncounterStatusCodes.Parse(r.State.Status) == EncounterStatus.Settled)
        {
            return EncounterCancellationRefusal.Settled;
        }

        return await ReceptionEndpoints.HasAnyRecordAsync(records, encounter, cancellationToken) ? EncounterCancellationRefusal.HasRecords : null;
    }

    public async Task<EncounterCancellationOutcome> CancelLockedAsync(
        EncounterCancellationGrant grant, EncounterId encounter, PatientId patient, string reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(grant);
        if (!EncounterCancellationReasons.TryNormalize(reason, out var normalized))
        {
            throw new ArgumentException("取消の理由が検査を通っていません。", nameof(reason));
        }

        if (await CanCancelLockedAsync(grant, encounter, patient, cancellationToken) is { } refusal)
        {
            return new EncounterCancellationOutcome.Refused(refusal);
        }

        var rows = (await store.LockRowsAsync(encounter, cancellationToken))!.Value;
        var restored = await CancelCoreAsync(store, recorder, rows.Encounter, rows.State, normalized, cancellationToken);
        return new EncounterCancellationOutcome.Cancelled(restored);
    }

    /// <summary>取消の遷移・監査・予約の戻し（受付の取消の口とこの口の共通の中身）。コミットしない。</summary>
    internal static async Task<AppointmentId?> CancelCoreAsync(
        EncounterStore store, IAuditRecorder recorder, EncounterRow encounter, StateRow state, string reason, CancellationToken ct)
    {
        var status = EncounterStatusCodes.Parse(state.Status);
        await store.TransitionAsync(encounter.Id, encounter.PatientId, state, EncounterStatus.Cancelled, Causes.Cancelled, reason, null, ct);
        recorder.Record(new AuditEvent(AuditAction.ReceptionEncounterCancelled, AuditOutcome.Succeeded)
        {
            Patient = encounter.PatientId,
            Target = new AuditTarget(AuditTargetType.Encounter, AuditTargetId.From(encounter.Id.Value)),
        });

        // 予約から作った受付なら、同じトランザクションで予約を予約済みに戻す（appointments.md 6.4節の3。ロックの順は encounter_state → appointment_state）。
        return await store.ReturnAppointmentOnCancelAsync(encounter, status, ct);
    }

    private void EnsureCaller(StaffId caller)
    {
        if (user.StaffId != caller)
        {
            throw new InvalidOperationException("受付を取り消す職員が、今の要求の職員と違います。");
        }
    }
}
