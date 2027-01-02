using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Zero.Modules.Patients;

namespace Zero.Modules.BillingLink;

/// <summary>試行の結果（台帳の結果の行に書く値。符号は visit-flow.md 5.3・billing-link.md 5.2）。</summary>
internal sealed record AttemptOutcome(string Outcome, string? ExternalVisitRef, string? ErrorCode, string? UnknownCause)
{
    /// <summary>照会の Found のとき、相手が返した中身（比べてから found か found_different にする。billing-link-m3.md 6.2）。台帳には書かない。</summary>
    public ReceiptVisitFacts? Facts { get; init; }

    /// <summary>found_different のときの違う項目。</summary>
    public IReadOnlyList<string>? DifferentItems { get; init; }

    /// <summary>中途データの相手の識別子（billing-medical-data.md 4.2。来院の識別子 <see cref="ExternalVisitRef"/> とは別の列に書く）。</summary>
    public string? ExternalDataRef { get; init; }

    /// <summary>一部だけ登録のとき、相手に残った部分（drugs・diseases）。</summary>
    public IReadOnlyList<string>? PartialRegistered { get; init; }

    /// <summary>中途データの照会で見つかった相手の中途データ（比べてから found か found_different にする。6.4）。台帳には書かない。</summary>
    public IReadOnlyList<ReceiptMedicalDataEntry>? MedicalDataEntries { get; init; }

    public static AttemptOutcome Unknown(UnknownCause cause, string? errorCode = null) => new(Outcomes.Unknown, null, errorCode, BillingStatusRules.CauseCode(cause));
}

/// <summary>
/// 会計の結果の照会の、境目で検証した答え（billing-link-m3.md 14.4 の表の1〜2）。<see cref="List"/> があれば一覧、<see cref="PatientNotFound"/> なら相手に患者がいない、
/// <see cref="UnavailableCause"/> があれば取得できなかった（照会の行の cause の符号）。
/// </summary>
internal sealed record SettlementCall(ReceiptSettlementList? List, bool PatientNotFound, string? UnavailableCause)
{
    public static SettlementCall Unavailable(UnknownCause cause) => new(null, false, BillingStatusRules.CauseCode(cause));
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

    /// <summary>
    /// その日のレセコンの受付の一覧（billing-link-m3.md 5節・6.4.3）。トランザクションの外で、DB の接続を持たずに呼ぶ。上限は部品の上限と同じ。
    /// 戻り値を境目で検証する：受付の識別子・患者番号・診療日（問い合わせた日）・診療科のどれかが検証を経ていない行が1つでもあれば一覧全体を Unknown にする
    /// （欠けた一覧を Listed にしない）。患者の氏名カナが ZERO の規則に合わない行は落とさず、その行のカナだけを null にする（比べられないとして止まる）。
    /// 外れた値は件数だけをログに出す（値は出さない）。
    /// </summary>
    public async Task<ReceiptVisitListOutcome> ListAsync(ReceiptVisitListQuery query)
    {
        var started = Stopwatch.GetTimestamp();
        using var signal = new CancellationTokenSource(options.AdapterTimeout);
        Task<ReceiptVisitListOutcome>? task = null;
        ReceiptVisitListOutcome? result;
        try
        {
            task = adapter.ListVisitsAsync(query, signal.Token);
            if (task is null)
            {
                return Unavailable(UnknownCause.MalformedResponse, null);
            }

            var wait = options.AdapterTimeout - Stopwatch.GetElapsedTime(started) + GraceAfterSignal(options);
            result = await task.WaitAsync(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, CancellationToken.None);
        }
        catch (TimeoutException) when (task is not null && !task.IsCompleted)
        {
            _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return Unavailable(UnknownCause.Timeout, null);
        }
        catch (OperationCanceledException) when (signal.IsCancellationRequested)
        {
            return Unavailable(UnknownCause.Timeout, null);
        }
        catch (Exception ex)
        {
            return Unavailable(UnknownCause.AdapterFault, ex.GetType().Name); // 型の名前だけ
        }

        switch (result)
        {
            case ReceiptVisitListOutcome.Listed { Items: { } items }:
                var checkedItems = new List<ReceiptVisitListItem>(items.Count);
                var kanaOutside = 0;
                foreach (var item in items)
                {
                    if (item is null || item.Ref.Value is null || item.Patient.Value is null || item.Department.Value is null || item.ServiceDate != query.ServiceDate
                        || item.Facts is null || item.Facts.Department.Value is null || (item.Facts.Physician is { } physician && physician.Value is null))
                    {
                        return Unavailable(UnknownCause.MalformedResponse, null);
                    }

                    var identity = item.PatientIdentity;
                    if (identity?.NameKana is { } kana && !PatientReading.TryCreateKey(kana, out _))
                    {
                        kanaOutside++;
                        identity = identity with { NameKana = null };
                    }

                    checkedItems.Add(item with { PatientIdentity = identity });
                }

                if (kanaOutside > 0)
                {
                    BillingLinkLog.ListKanaOutsideRules(logger, kanaOutside);
                }

                return new ReceiptVisitListOutcome.Listed(checkedItems);
            case ReceiptVisitListOutcome.Unknown u when Enum.IsDefined(u.Cause):
                BillingLinkLog.ListUnavailable(logger, BillingStatusRules.CauseCode(u.Cause), null);
                return u;
            default:
                return Unavailable(UnknownCause.MalformedResponse, null);
        }
    }

    /// <summary>
    /// 会計の結果の照会（billing-link-m3.md 14.4 の4・14.7）。トランザクションの外で、DB の接続を持たずに呼ぶ。上限は部品の上限と同じ。
    /// 戻り値を境目で検証し、照会の行に書ける形（<see cref="SettlementCall"/>）にする：伝票番号・まとめ伝票番号・診療科・患者番号が検証を経ていない、
    /// 請求額・入金額が負（相手の形が外れている。DB の CHECK で 500 にせず「取得できなかった」の行を残す。PR #570 の security の推奨2）なら malformed_response。
    /// 患者の氏名カナが ZERO の規則に合わなければ、カナだけを null にする（比べられないとして止まる）。部品の例外は adapter_fault（型の名前だけをログに出す）。
    /// </summary>
    public async Task<SettlementCall> FindSettlementsAsync(ReceiptSettlementQuery query)
    {
        var started = Stopwatch.GetTimestamp();
        using var signal = new CancellationTokenSource(options.AdapterTimeout);
        Task<ReceiptSettlementOutcome>? task = null;
        ReceiptSettlementOutcome? result;
        try
        {
            task = adapter.FindSettlementsAsync(query, signal.Token);
            if (task is null)
            {
                return SettlementCall.Unavailable(UnknownCause.MalformedResponse);
            }

            var wait = options.AdapterTimeout - Stopwatch.GetElapsedTime(started) + GraceAfterSignal(options);
            result = await task.WaitAsync(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, CancellationToken.None);
        }
        catch (TimeoutException) when (task is not null && !task.IsCompleted)
        {
            _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return SettlementCall.Unavailable(UnknownCause.Timeout);
        }
        catch (OperationCanceledException) when (signal.IsCancellationRequested)
        {
            return SettlementCall.Unavailable(UnknownCause.Timeout);
        }
        catch (Exception ex)
        {
            BillingLinkLog.ListUnavailable(logger, BillingStatusRules.CauseCode(UnknownCause.AdapterFault), ex.GetType().Name); // 型の名前だけ
            return SettlementCall.Unavailable(UnknownCause.AdapterFault);
        }

        switch (result)
        {
            case ReceiptSettlementOutcome.Listed { List: { Patient.Value: not null, Invoices: { } invoices } list }:
                if (invoices.Any(i => i is null || i.Number.Value is null || (i.Group is { } g && g.Value is null) || i.Department.Value is null
                    || i.Billed is { Value: < 0 } || i.Paid is { Value: < 0 }))
                {
                    return SettlementCall.Unavailable(UnknownCause.MalformedResponse);
                }

                var identity = list.PatientIdentity;
                if (identity?.NameKana is { } kana && !PatientReading.TryCreateKey(kana, out _))
                {
                    BillingLinkLog.ListKanaOutsideRules(logger, 1);
                    identity = identity with { NameKana = null };
                }

                return new SettlementCall(list with { PatientIdentity = identity, Invoices = [.. invoices] }, PatientNotFound: false, null);
            case ReceiptSettlementOutcome.PatientNotFound:
                return new SettlementCall(null, PatientNotFound: true, null);
            case ReceiptSettlementOutcome.AuthFailure a when CodeOk(a.Code):
                return new SettlementCall(null, false, SettlementCauses.AuthFailure);
            case ReceiptSettlementOutcome.NotDelivered:
                return new SettlementCall(null, false, SettlementCauses.NotDelivered);
            case ReceiptSettlementOutcome.Unknown u when CodeOk(u.Code) && u.Cause is UnknownCause.Timeout or UnknownCause.Transport or UnknownCause.AdapterFault or UnknownCause.MalformedResponse:
                return SettlementCall.Unavailable(u.Cause);
            default:
                // 照会の口は二重登録の疑い・警告・一致の曖昧さを返さない（14.5 の CHECK の一覧の外）。検証を経ていない値・知らない派生の型も同じ。
                return SettlementCall.Unavailable(UnknownCause.MalformedResponse);
        }
    }

    /// <summary>
    /// 患者の照会（orca-adapter.md 4.1・4.5。#1636）。トランザクションの外で、DB の接続を持たずに呼ぶ。上限は部品の上限と同じ。
    /// 戻り値を境目で検証する：番号が検証を経ていなければ「照会できない」、カナが ZERO の規則に合わない・性別が一覧にないときは、その項目だけを null にする（比べられないとして扱う）。
    /// 答えないこと（NotSupported）を受け入れるのは、部品が <see cref="ReceiptSystemTraits.PatientInquiryOptional"/> を真とするとき（模擬）だけで、ほかは「照会できない」と読む。
    /// ログに値を出さない。
    /// </summary>
    public async Task<PatientCall> FindPatientAsync(ReceiptPatientQuery query)
    {
        var started = Stopwatch.GetTimestamp();
        using var signal = new CancellationTokenSource(options.AdapterTimeout);
        Task<ReceiptPatientOutcome>? task = null;
        ReceiptPatientOutcome? result;
        try
        {
            task = adapter.FindPatientAsync(query, signal.Token);
            if (task is null)
            {
                return PatientUnavailable(UnknownCause.MalformedResponse, null);
            }

            var wait = options.AdapterTimeout - Stopwatch.GetElapsedTime(started) + GraceAfterSignal(options);
            result = await task.WaitAsync(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, CancellationToken.None);
        }
        catch (TimeoutException) when (task is not null && !task.IsCompleted)
        {
            _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return PatientUnavailable(UnknownCause.Timeout, null);
        }
        catch (OperationCanceledException) when (signal.IsCancellationRequested)
        {
            return PatientUnavailable(UnknownCause.Timeout, null);
        }
        catch (Exception ex)
        {
            return PatientUnavailable(UnknownCause.AdapterFault, ex.GetType().Name); // 型の名前だけ
        }

        switch (result)
        {
            case ReceiptPatientOutcome.Found { Patient: { Number.Value: not null, Identity: { } identity } patient }:
                if (identity.NameKana is { } kana && !PatientReading.TryCreateKey(kana, out _))
                {
                    BillingLinkLog.PatientKanaOutsideRules(logger);
                    identity = identity with { NameKana = null };
                }

                if (identity.Sex is { } sex && !Enum.IsDefined(sex))
                {
                    identity = identity with { Sex = null };
                }

                return new PatientCall(PatientCallKind.Found, patient with { Identity = identity });
            case ReceiptPatientOutcome.NotFound:
                return new PatientCall(PatientCallKind.NotFound, null);
            case ReceiptPatientOutcome.NotSupported when adapter.DescribeTraits() is { PatientInquiryOptional: true }:
                return new PatientCall(PatientCallKind.NotSupported, null);
            case ReceiptPatientOutcome.AuthFailure:
                BillingLinkLog.PatientUnavailable(logger, "auth_failure", null);
                return PatientCall.Unavailable;
            case ReceiptPatientOutcome.NotDelivered:
                BillingLinkLog.PatientUnavailable(logger, "not_delivered", null);
                return PatientCall.Unavailable;
            case ReceiptPatientOutcome.Unknown u when Enum.IsDefined(u.Cause):
                return PatientUnavailable(u.Cause, null);
            default:
                return PatientUnavailable(UnknownCause.MalformedResponse, null);
        }
    }

    private PatientCall PatientUnavailable(UnknownCause cause, string? exceptionType)
    {
        BillingLinkLog.PatientUnavailable(logger, BillingStatusRules.CauseCode(cause), exceptionType);
        return PatientCall.Unavailable;
    }

    private ReceiptVisitListOutcome.Unknown Unavailable(UnknownCause cause, string? exceptionType)
    {
        BillingLinkLog.ListUnavailable(logger, BillingStatusRules.CauseCode(cause), exceptionType);
        return new ReceiptVisitListOutcome.Unknown(cause, null);
    }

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
        ReceiptSubmitOutcome.AcceptedWithWarning { Reference.Value: { } reference, Warning.Value: { } warning } => new(Outcomes.AcceptedWithWarning, reference, warning, null),
        ReceiptSubmitOutcome.Rejected { Code.Value: { } code } => new(Outcomes.Rejected, null, code, null),
        ReceiptSubmitOutcome.AuthFailure a when CodeOk(a.Code) => new(Outcomes.AuthFailure, null, a.Code?.Value, null),
        ReceiptSubmitOutcome.OtherTerminalInUse o when CodeOk(o.Code) => new(Outcomes.OtherTerminalInUse, null, o.Code?.Value, null),
        ReceiptSubmitOutcome.NotDelivered => new(Outcomes.NotDelivered, null, null, null),
        ReceiptSubmitOutcome.Unknown u when CodeOk(u.Code) && FromAdapter(u.Cause) => AttemptOutcome.Unknown(u.Cause, u.Code?.Value),
        _ => AttemptOutcome.Unknown(UnknownCause.MalformedResponse),
    };

    // ---- 中途データ（billing-medical-data.md 5節・6.1・6.4・6.6） ----

    public Task<AttemptOutcome> SubmitMedicalDataAsync(ReceiptMedicalDataSubmission submission, long startedTimestamp, Guid attemptId) =>
        InvokeAsync("send", ct => adapter.SubmitMedicalDataAsync(submission, ct), ReadMedicalSubmit, startedTimestamp, submission.SubmissionId.Value, attemptId);

    /// <summary>中途データの照会（6.4）。Found の中身は呼ぶ側が比べる。一覧は outcome = found（比べる前の仮の値）で返し、件数は <see cref="AttemptOutcome.MedicalDataEntries"/>。</summary>
    public Task<AttemptOutcome> FindMedicalDataAsync(ReceiptMedicalDataQuery query, long startedTimestamp, Guid submissionId, Guid attemptId) =>
        InvokeAsync("inquire", ct => adapter.FindMedicalDataAsync(query, ct), ReadMedicalList, startedTimestamp, submissionId, attemptId);

    /// <summary>送る前の確かめの一覧（6.1 の手順7a）。トランザクションの外で呼ぶ。読めなければ null。</summary>
    public async Task<IReadOnlyList<ReceiptMedicalDataEntry>?> ListMedicalDataAsync(ReceiptMedicalDataQuery query)
    {
        var outcome = await InvokeAsync("list", ct => adapter.FindMedicalDataAsync(query, ct), ReadMedicalList, Stopwatch.GetTimestamp(), Guid.Empty, Guid.Empty);
        return outcome.Outcome == Outcomes.Found ? outcome.MedicalDataEntries : null;
    }

    /// <summary>「会計待ち」の印（6.6）。トランザクションの外で呼ぶ。結果は印の表の outcome の符号と、あれば符号。</summary>
    public async Task<(string Outcome, string? Code)> MarkAwaitingBillingAsync(ReceiptVisitMark mark, Guid submissionId)
    {
        var outcome = await InvokeAsync("mark", ct => adapter.MarkAwaitingBillingAsync(mark, ct), ReadMark, Stopwatch.GetTimestamp(), submissionId, Guid.Empty);
        return (outcome.Outcome, outcome.ErrorCode);
    }

    internal static AttemptOutcome ReadMedicalSubmit(ReceiptMedicalDataOutcome? outcome) => outcome switch
    {
        ReceiptMedicalDataOutcome.Accepted { Reference.Value: { } reference } => new(Outcomes.Accepted, null, null, null) { ExternalDataRef = reference },
        ReceiptMedicalDataOutcome.AcceptedWithWarning { Reference.Value: { } reference, Warning.Value: { } warning } =>
            new(Outcomes.AcceptedWithWarning, null, warning, null) { ExternalDataRef = reference },
        ReceiptMedicalDataOutcome.Partial { Reference.Value: { } reference } p when Enum.IsDefined(p.Registered) =>
            new(Outcomes.Partial, null, null, null) { ExternalDataRef = reference, PartialRegistered = [p.Registered == MedicalDataPart.Drugs ? "drugs" : "diseases"] },
        ReceiptMedicalDataOutcome.Rejected { Code.Value: { } code } => new(Outcomes.Rejected, null, code, null),
        ReceiptMedicalDataOutcome.AuthFailure a when CodeOk(a.Code) => new(Outcomes.AuthFailure, null, a.Code?.Value, null),
        ReceiptMedicalDataOutcome.OtherTerminalInUse o when CodeOk(o.Code) => new(Outcomes.OtherTerminalInUse, null, o.Code?.Value, null),
        ReceiptMedicalDataOutcome.NotDelivered => new(Outcomes.NotDelivered, null, null, null),
        ReceiptMedicalDataOutcome.Unknown u when CodeOk(u.Code) && FromAdapter(u.Cause) => AttemptOutcome.Unknown(u.Cause, u.Code?.Value),
        _ => AttemptOutcome.Unknown(UnknownCause.MalformedResponse),
    };

    /// <summary>照会の一覧を境目で検証する。識別子・診療科が検証を経ていない行、医師コードが default の行が1つでもあれば Unknown（欠けた一覧を Listed にしない）。</summary>
    private static AttemptOutcome ReadMedicalList(ReceiptMedicalDataListOutcome? outcome) => outcome switch
    {
        ReceiptMedicalDataListOutcome.Listed { Entries: { } entries } when entries.All(e => e is not null && e.Reference.Value is not null
            && e.Department.Value is not null && (e.Physician is null || e.Physician.Value.Value is not null)) =>
            new(Outcomes.Found, null, null, null) { MedicalDataEntries = entries },
        ReceiptMedicalDataListOutcome.Unknown u when CodeOk(u.Code) && FromAdapter(u.Cause) => AttemptOutcome.Unknown(u.Cause, u.Code?.Value),
        _ => AttemptOutcome.Unknown(UnknownCause.MalformedResponse),
    };

    private static AttemptOutcome ReadMark(ReceiptMarkOutcome? outcome) => outcome switch
    {
        ReceiptMarkOutcome.Marked => new("marked", null, null, null),
        ReceiptMarkOutcome.Rejected { Code.Value: { } code } => new("rejected", null, code, null),
        ReceiptMarkOutcome.NotDelivered => new("not_delivered", null, null, null),
        ReceiptMarkOutcome.Unknown u when CodeOk(u.Code) => new("unknown", null, u.Code?.Value, null),
        _ => new("unknown", null, null, null),
    };

    // ---- 削除と受付の取消（billing-link-m3.md 12.4・12.6・12.7。#431） ----

    public Task<AttemptOutcome> DeleteMedicalDataAsync(ReceiptMedicalDataDeletion deletion, long startedTimestamp, Guid attemptId) =>
        InvokeAsync("delete", ct => adapter.DeleteMedicalDataAsync(deletion, ct), ReadDelete, startedTimestamp, deletion.SubmissionId.Value, attemptId);

    public Task<AttemptOutcome> CancelVisitAsync(ReceiptVisitCancellation cancellation, long startedTimestamp, Guid attemptId) =>
        InvokeAsync("cancel", ct => adapter.CancelVisitAsync(cancellation, ct), ReadCancel, startedTimestamp, cancellation.SubmissionId.Value, attemptId);

    /// <summary>削除の戻り値（12.4 の表）。相手にない（NotFound）は削除済みと読む（送り直しの送る前の確かめが残りを数える）。</summary>
    internal static AttemptOutcome ReadDelete(ReceiptMedicalDataDeleteOutcome? outcome) => outcome switch
    {
        ReceiptMedicalDataDeleteOutcome.Deleted or ReceiptMedicalDataDeleteOutcome.NotFound => new(Outcomes.Deleted, null, null, null),
        ReceiptMedicalDataDeleteOutcome.Rejected { Code.Value: { } code } => new(Outcomes.Rejected, null, code, null),
        ReceiptMedicalDataDeleteOutcome.AuthFailure a when CodeOk(a.Code) => new(Outcomes.AuthFailure, null, a.Code?.Value, null),
        ReceiptMedicalDataDeleteOutcome.OtherTerminalInUse o when CodeOk(o.Code) => new(Outcomes.OtherTerminalInUse, null, o.Code?.Value, null),
        ReceiptMedicalDataDeleteOutcome.NotDelivered => new(Outcomes.NotDelivered, null, null, null),
        ReceiptMedicalDataDeleteOutcome.Unknown u when CodeOk(u.Code) && FromAdapter(u.Cause) => AttemptOutcome.Unknown(u.Cause, u.Code?.Value),
        _ => AttemptOutcome.Unknown(UnknownCause.MalformedResponse),
    };

    /// <summary>受付の取消の戻り値（12.6 の表）。相手にない（NotFound）は取り消せたと読む。</summary>
    internal static AttemptOutcome ReadCancel(ReceiptVisitCancelOutcome? outcome) => outcome switch
    {
        ReceiptVisitCancelOutcome.Cancelled or ReceiptVisitCancelOutcome.NotFound => new(Outcomes.Cancelled, null, null, null),
        ReceiptVisitCancelOutcome.Rejected { Code.Value: { } code } => new(Outcomes.Rejected, null, code, null),
        ReceiptVisitCancelOutcome.AuthFailure a when CodeOk(a.Code) => new(Outcomes.AuthFailure, null, a.Code?.Value, null),
        ReceiptVisitCancelOutcome.OtherTerminalInUse o when CodeOk(o.Code) => new(Outcomes.OtherTerminalInUse, null, o.Code?.Value, null),
        ReceiptVisitCancelOutcome.NotDelivered => new(Outcomes.NotDelivered, null, null, null),
        ReceiptVisitCancelOutcome.Unknown u when CodeOk(u.Code) && FromAdapter(u.Cause) => AttemptOutcome.Unknown(u.Cause, u.Code?.Value),
        _ => AttemptOutcome.Unknown(UnknownCause.MalformedResponse),
    };

    /// <summary>照会の戻り値を台帳の値にする。</summary>
    internal static AttemptOutcome ReadInquiry(ReceiptInquiryOutcome? outcome) => outcome switch
    {
        ReceiptInquiryOutcome.Found { Reference.Value: { } reference, Facts: { Department.Value: not null } facts } when FactsOk(facts) =>
            new(Outcomes.Found, reference, null, null) { Facts = facts },
        ReceiptInquiryOutcome.NotFound => new(Outcomes.NotFound, null, null, null),
        ReceiptInquiryOutcome.Unknown u when CodeOk(u.Code) && FromAdapter(u.Cause) => AttemptOutcome.Unknown(u.Cause, u.Code?.Value),
        _ => AttemptOutcome.Unknown(UnknownCause.MalformedResponse),
    };

    /// <summary>部品が返してよい原因（BillingLink だけが付ける encounter_already_linked は除く）。</summary>
    private static bool FromAdapter(UnknownCause cause) => Enum.IsDefined(cause) && cause != UnknownCause.EncounterAlreadyLinked;

    /// <summary>中身の医師コードは、あれば検証を経た値（default でない）。</summary>
    private static bool FactsOk(ReceiptVisitFacts facts) => facts.Physician is null || facts.Physician.Value.Value is not null;

    /// <summary>符号がない、または検証を経た値（default でない）。</summary>
    private static bool CodeOk(ReceiptErrorCode? code) => code is null || code.Value.Value is not null;
}
