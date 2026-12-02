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
    /// <param name="accessReason">理由の符号（<see cref="AccessReason"/> の一覧）。選ばせない設定では無くてよい。</param>
    Task<PatientOpenDecision> OpenAsync(PatientId patient, bool hasAppointmentToday, string? accessReason, CancellationToken cancellationToken);
}

internal sealed class PatientAccessAudit(IUnitOfWork unitOfWork, AuditSettingStore settings, IAuditRecorder recorder) : IPatientAccessAudit
{
    public async Task<PatientOpenDecision> OpenAsync(PatientId patient, bool hasAppointmentToday, string? accessReason, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        AccessReason? reason = null;
        if (!string.IsNullOrEmpty(accessReason) && !AccessReason.TryParse(accessReason, out reason))
        {
            return PatientOpenDecision.InvalidReason;
        }

        if (hasAppointmentToday)
        {
            recorder.Record(new AuditEvent(AuditAction.PatientViewed, AuditOutcome.Succeeded) { Patient = patient, Target = AuditTarget.OfPatient(patient) });
            return PatientOpenDecision.Allowed;
        }

        if (reason is null && await settings.AccessReasonRequiredAsync(cancellationToken))
        {
            await recorder.RecordFailureAsync(
                new AuditEvent(AuditAction.PatientViewedWithoutAppointment, AuditOutcome.Denied) { Patient = patient, Target = AuditTarget.OfPatient(patient) },
                cancellationToken);
            return PatientOpenDecision.ReasonRequired;
        }

        recorder.Record(new AuditEvent(AuditAction.PatientViewedWithoutAppointment, AuditOutcome.Succeeded)
        {
            Patient = patient, Target = AuditTarget.OfPatient(patient), AccessReason = reason,
        });
        return PatientOpenDecision.Allowed;
    }
}
