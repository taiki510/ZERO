using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Zero.Modules.BillingLink;

/// <summary>試行の結果（台帳の結果の行に書く値。符号は visit-flow.md 5.3・billing-link.md 5.2）。</summary>
internal sealed record AttemptOutcome(string Outcome, string? ExternalVisitRef, string? ErrorCode, string? UnknownCause)
{
    public static AttemptOutcome Unknown(UnknownCause cause, string? errorCode = null) => new(Outcomes.Unknown, null, errorCode, BillingStatusRules.CauseCode(cause));
}

/// <summary>
/// 部品の呼び出し（docs/specs/billing-link.md 6.0 の2〜4）。トランザクションの外で、DB の接続を持たずに呼ぶ。
/// <list type="bullet">
/// <item>上限は試行の行を足す文の直前から測る（単調な時計）。残りがなければ呼ばずに unknown（timeout）。</item>
/// <item>取り消しの合図は要求の中断とつながず、残りの時間だけで切る。合図に従わない部品でも、こちらの待ちは「残り + 短い猶予」で終わる。</item>
/// <item>戻り値・例外の読み替え（6.0 の4）。例外は型の名前だけをログに出す。</item>
/// </list>
/// </summary>
internal sealed class AdapterInvoker(IReceiptSystemAdapter adapter, BillingLinkOptions options, ILogger<AdapterInvoker> logger)
{
    /// <summary>合図を出してから、従わない部品を待つ猶予。試行の期限との差（AttemptDeadlineMargin、1秒以上）より短い。</summary>
    internal static TimeSpan GraceAfterSignal(BillingLinkOptions options) =>
        TimeSpan.FromTicks(Math.Min(TimeSpan.FromSeconds(1).Ticks, options.AttemptDeadlineMargin.Ticks / 2));

    public Task<AttemptOutcome> SubmitAsync(ReceiptVisitSubmission submission, long startedTimestamp, Guid attemptId) =>
        InvokeAsync("send", ct => adapter.SubmitVisitAsync(submission, ct), ReadSubmit, startedTimestamp, submission.SubmissionId.Value, attemptId);

    public Task<AttemptOutcome> FindAsync(ReceiptVisitQuery query, long startedTimestamp, Guid submissionId, Guid attemptId) =>
        InvokeAsync("inquire", ct => adapter.FindVisitAsync(query, ct), ReadInquiry, startedTimestamp, submissionId, attemptId);

    private async Task<AttemptOutcome> InvokeAsync<T>(
        string operation, Func<CancellationToken, Task<T>> call, Func<T?, AttemptOutcome> read, long startedTimestamp, Guid submissionId, Guid attemptId)
        where T : class
    {
        var remaining = options.AdapterTimeout - Stopwatch.GetElapsedTime(startedTimestamp);
        if (remaining <= TimeSpan.Zero)
        {
            return AttemptOutcome.Unknown(UnknownCause.Timeout); // ロックの待ちなどで上限を使い切った。呼ばない（3.4）
        }

        using var signal = new CancellationTokenSource(remaining);
        Task<T>? task = null;
        try
        {
            task = call(signal.Token);
            if (task is null)
            {
                return AttemptOutcome.Unknown(UnknownCause.MalformedResponse);
            }

            var wait = options.AdapterTimeout - Stopwatch.GetElapsedTime(startedTimestamp) + GraceAfterSignal(options);
            var result = await task.WaitAsync(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, CancellationToken.None);
            return read(result);
        }
        catch (TimeoutException) when (task is not null && !task.IsCompleted)
        {
            // 部品が合図に従わなかった。こちらの待ちは終え、後ろで残る Task の例外は観測して捨てる（未観測の例外にしない）。
            BillingLinkLog.AdapterIgnoredCancellation(logger, operation, submissionId, attemptId);
            _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return AttemptOutcome.Unknown(UnknownCause.Timeout);
        }
        catch (OperationCanceledException) when (signal.IsCancellationRequested)
        {
            return AttemptOutcome.Unknown(UnknownCause.Timeout);
        }
        catch (Exception ex)
        {
            // 部品の不具合はどの例外でも unknown（adapter_fault）に読み替え、要求の外へ漏らさない（billing-link.md 6.0 の4、8節）。
            BillingLinkLog.AdapterThrew(logger, operation, submissionId, attemptId, ex.GetType().Name); // 型の名前だけ（文言・呼び出しの跡は出さない）

            return AttemptOutcome.Unknown(UnknownCause.AdapterFault);
        }
    }

    /// <summary>送信の戻り値を台帳の値にする。検証を経ていない値（null、default の値の型、知らない派生の型）は malformed_response。</summary>
    internal static AttemptOutcome ReadSubmit(ReceiptSubmitOutcome? outcome) => outcome switch
    {
        ReceiptSubmitOutcome.Accepted { Reference.Value: { } reference } => new(Outcomes.Accepted, reference, null, null),
        ReceiptSubmitOutcome.Rejected { Code.Value: { } code } => new(Outcomes.Rejected, null, code, null),
        ReceiptSubmitOutcome.AuthFailure a when CodeOk(a.Code) => new(Outcomes.AuthFailure, null, a.Code?.Value, null),
        ReceiptSubmitOutcome.OtherTerminalInUse o when CodeOk(o.Code) => new(Outcomes.OtherTerminalInUse, null, o.Code?.Value, null),
        ReceiptSubmitOutcome.NotDelivered => new(Outcomes.NotDelivered, null, null, null),
        ReceiptSubmitOutcome.Unknown u when CodeOk(u.Code) && Enum.IsDefined(u.Cause) => AttemptOutcome.Unknown(Recordable(u.Cause), u.Code?.Value),
        _ => AttemptOutcome.Unknown(UnknownCause.MalformedResponse),
    };

    /// <summary>照会の戻り値を台帳の値にする。</summary>
    internal static AttemptOutcome ReadInquiry(ReceiptInquiryOutcome? outcome) => outcome switch
    {
        ReceiptInquiryOutcome.Found { Reference.Value: { } reference } => new(Outcomes.Found, reference, null, null),
        ReceiptInquiryOutcome.NotFound => new(Outcomes.NotFound, null, null, null),
        ReceiptInquiryOutcome.Unknown u when CodeOk(u.Code) && Enum.IsDefined(u.Cause) => AttemptOutcome.Unknown(Recordable(u.Cause), u.Code?.Value),
        _ => AttemptOutcome.Unknown(UnknownCause.MalformedResponse),
    };

    /// <summary>
    /// 結果の表に書ける原因にする。<see cref="UnknownCause.AmbiguousMatch"/>（照会で受付を1件に絞れない。billing-link-m3.md 5節）は、
    /// 結果の表の CHECK に <c>'ambiguous_match'</c> を足す BL-3（#429）まで <see cref="UnknownCause.MalformedResponse"/> として書く（どちらも「不明」で、受理にしない）。
    /// </summary>
    internal static UnknownCause Recordable(UnknownCause cause) => cause == UnknownCause.AmbiguousMatch ? UnknownCause.MalformedResponse : cause;

    /// <summary>符号がない、または検証を経た値（default でない）。</summary>
    private static bool CodeOk(ReceiptErrorCode? code) => code is null || code.Value.Value is not null;
}
