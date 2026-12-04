using Microsoft.Extensions.Logging;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 会計連携のログ（docs/specs/billing-link.md 9節、visit-flow.md 9.3）。出すのは操作の種類・送信と試行のID・結果の分類と不明の原因・例外の型の名前だけ。
/// 患者番号・送った内容・相手の応答・例外の文言（Message・ToString）は出さない。相関ID（要求の追跡ID）はログの範囲（scope）が付ける。
/// </summary>
internal static partial class BillingLinkLog
{
    [LoggerMessage(EventId = 24601, Level = LogLevel.Information, Message = "会計連携の試行の結果：操作={Operation} 送信={SubmissionId} 試行={AttemptId} 結果={Outcome} 原因={Cause}")]
    public static partial void AttemptFinished(ILogger logger, string operation, Guid submissionId, Guid attemptId, string outcome, string? cause);

    [LoggerMessage(EventId = 24602, Level = LogLevel.Warning, Message = "部品が取り消しの合図に従わなかった：操作={Operation} 送信={SubmissionId} 試行={AttemptId}")]
    public static partial void AdapterIgnoredCancellation(ILogger logger, string operation, Guid submissionId, Guid attemptId);

    [LoggerMessage(EventId = 24603, Level = LogLevel.Warning, Message = "部品が例外を投げた：操作={Operation} 送信={SubmissionId} 試行={AttemptId} 例外の型={ExceptionType}")]
    public static partial void AdapterThrew(ILogger logger, string operation, Guid submissionId, Guid attemptId, string exceptionType);

    [LoggerMessage(EventId = 24604, Level = LogLevel.Error, Message = "会計連携の試行の結果を記録できなかった：操作={Operation} 送信={SubmissionId} 試行={AttemptId} 結果={Outcome} 例外の型={ExceptionType}")]
    public static partial void ResultNotRecorded(ILogger logger, string operation, Guid submissionId, Guid attemptId, string outcome, string exceptionType);

    [LoggerMessage(EventId = 24605, Level = LogLevel.Error, Message = "部品に渡す医療機関が今の医療機関と違うので呼ばなかった：送信={SubmissionId} 試行={AttemptId}")]
    public static partial void TenantMismatch(ILogger logger, Guid submissionId, Guid attemptId);
}
