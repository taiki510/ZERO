using Microsoft.Extensions.Logging;

namespace Zero.Modules.Reception;

/// <summary>
/// 受付と予約のログ（docs/specs/appointments.md 8.3節）。出すのは操作の種類・予約と受付の ID・状態の符号だけ。
/// 患者ID・氏名・予約のメモ・理由の文・記録の中身は出さない。相関ID（要求の追跡ID）はログの範囲（scope）が付ける。
/// </summary>
internal static partial class ReceptionLog
{
    [LoggerMessage(EventId = 25101, Level = LogLevel.Warning,
        Message = "予約と受付が食い違っていたので、予約を変えずに操作を通した：操作={Operation} 予約={AppointmentId} 受付={EncounterId} 予約の状態={AppointmentStatus}")]
    public static partial void AppointmentInconsistency(ILogger logger, string operation, Guid appointmentId, Guid encounterId, string appointmentStatus);
}
