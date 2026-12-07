using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Audit;

/// <summary>患者の記録を開いてよいかの判断（REQ-702 の1・2）。</summary>
public enum PatientOpenDecision
{
    /// <summary>開いてよい。閲覧の記録は積んである（コミットの直前に書かれる）。</summary>
    Allowed,

    /// <summary>医療機関の設定で理由を選ばせることになっているのに、理由がない。拒否を記録した。患者情報を返さない。</summary>
    ReasonRequired,

    /// <summary>理由が符号の一覧にない（自由記述など）。記録はしない（入力の誤り）。患者情報を返さない。</summary>
    InvalidReason,
}

/// <summary>
/// 患者の記録を開くときの監査（REQ-702・REQ-704 の1、NFR-016 の2・3）。患者・記録のモジュールが、患者情報を読む前に呼ぶ。
/// その日に受付があるかどうかは呼び出し側（受付を持つモジュール）が決めて渡す。受付がなければ <c>patient.viewed_without_appointment</c>、
/// あれば <c>patient.viewed</c> として記録を積む。閲覧の応答はコミットの成功の後に書き出す（4節の手順4。監査に書けなければ患者情報を返さない）。
/// </summary>
public interface IPatientAccessAudit
{
    /// <summary>
    /// 開いてよいかを決め、閲覧の記録を積む。作業の単位のトランザクションが開いていなければ開く。
    /// <see cref="PatientOpenDecision.ReasonRequired"/> を返すときは、拒否の記録を新しいトランザクションで書くため、
    /// 呼び出し側が開いていたトランザクションは取り消されている（それまでの業務の書き込みは残らない。続けて書き込むと CommitAsync が例外になる）。
    /// 拒否の記録は <paramref name="cancellationToken"/> と切り離し、上限の時間だけで切る。要求の取り消し（RequestAborted）を渡しても、
    /// 送ってすぐ接続を切るだけで拒否の記録を避けることはできない。
    /// </summary>
    /// <param name="accessReason">理由の符号（<see cref="AccessReason"/> の一覧）。選ばせない設定では無くてよい。</param>
    Task<PatientOpenDecision> OpenAsync(PatientId patient, bool hasAppointmentToday, string? accessReason, CancellationToken cancellationToken);

    /// <summary>
    /// <see cref="OpenAsync(PatientId, bool, string?, CancellationToken)"/> と同じ。閲覧の記録の対象に、読んだものの種類（<paramref name="target"/>）を入れる
    /// （docs/specs/patient-background.md 9節。null なら患者）。記録は1件で、患者IDは <paramref name="patient"/>。
    /// </summary>
    Task<PatientOpenDecision> OpenAsync(PatientId patient, bool hasAppointmentToday, string? accessReason, AuditTarget? target, CancellationToken cancellationToken);
}

internal sealed class PatientAccessAudit(IUnitOfWork unitOfWork, AuditSettingStore settings, IAuditRecorder recorder) : IPatientAccessAudit
{
    /// <summary>
    /// 受付のない患者を理由なしに開こうとしたときの、設定の読み出しと拒否の記録の上限の時間。要求の取り消しとは切り離す
    /// （OperationDenialRecorder と同じ。PR #140 のセキュリティレビュー R-1）。DB が応答しないときに要求を抱え続けないよう、上限だけを付ける。
    /// </summary>
    private static readonly TimeSpan DenialRecordTimeout = TimeSpan.FromSeconds(10);

    public Task<PatientOpenDecision> OpenAsync(PatientId patient, bool hasAppointmentToday, string? accessReason, CancellationToken cancellationToken) =>
        OpenAsync(patient, hasAppointmentToday, accessReason, null, cancellationToken);

    public async Task<PatientOpenDecision> OpenAsync(PatientId patient, bool hasAppointmentToday, string? accessReason, AuditTarget? target, CancellationToken cancellationToken)
    {
        var viewed = target ?? AuditTarget.OfPatient(patient);
        await unitOfWork.BeginAsync(cancellationToken);
        AccessReason? reason = null;
        if (!string.IsNullOrEmpty(accessReason) && !AccessReason.TryParse(accessReason, out reason))
        {
            return PatientOpenDecision.InvalidReason;
        }

        if (hasAppointmentToday)
        {
            recorder.Record(new AuditEvent(AuditAction.PatientViewed, AuditOutcome.Succeeded) { Patient = patient, Target = viewed });
            return PatientOpenDecision.Allowed;
        }

        if (reason is null)
        {
            using var timeout = new CancellationTokenSource(DenialRecordTimeout);
            if (await settings.AccessReasonRequiredAsync(timeout.Token))
            {
                await recorder.RecordFailureAsync(
                    new AuditEvent(AuditAction.PatientViewedWithoutAppointment, AuditOutcome.Denied) { Patient = patient, Target = viewed },
                    timeout.Token);
                return PatientOpenDecision.ReasonRequired;
            }
        }

        recorder.Record(new AuditEvent(AuditAction.PatientViewedWithoutAppointment, AuditOutcome.Succeeded)
        {
            Patient = patient, Target = viewed, AccessReason = reason,
        });
        return PatientOpenDecision.Allowed;
    }
}
