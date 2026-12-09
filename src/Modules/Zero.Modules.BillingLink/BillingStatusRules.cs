using Zero.Modules.Reception;

namespace Zero.Modules.BillingLink;

/// <summary>試行の種類（DB の mode の符号）。</summary>
internal static class AttemptModes
{
    public const string Send = "send";
    public const string Inquire = "inquire";
}

/// <summary>結果の分類（DB の outcome の符号。visit-flow.md 5.3）。</summary>
internal static class Outcomes
{
    public const string Accepted = "accepted";
    public const string AcceptedWithWarning = "accepted_with_warning";
    public const string Partial = "partial";
    public const string Rejected = "rejected";
    public const string AuthFailure = "auth_failure";
    public const string OtherTerminalInUse = "other_terminal_in_use";
    public const string NotDelivered = "not_delivered";
    public const string Unknown = "unknown";
    public const string Found = "found";
    public const string FoundDifferent = "found_different";
    public const string NotFound = "not_found";

    /// <summary>削除の送信・照会：相手から消えた（billing-link-m3.md 12.4）。</summary>
    public const string Deleted = "deleted";

    /// <summary>削除・取消の照会：相手にまだある（12.4・12.6）。</summary>
    public const string StillPresent = "still_present";

    /// <summary>レセコンの受付の取消の送信・照会：相手の受付がない（12.6）。</summary>
    public const string Cancelled = "cancelled";
}

/// <summary>
/// 連携の状態を決める関数（docs/specs/billing-link.md 6.4、visit-flow.md 5.3 の「連携の状態」の表）。受付一覧（IEncounterBillingStatusSource）と
/// API の state の両方がこれだけを使う（一覧と画面Bの表示が食い違わない）。時刻はどちらも DB の時刻。
/// </summary>
internal static class BillingStatusRules
{
    /// <param name="mode">最後の試行の種類。送信がなければ null。</param>
    /// <param name="outcome">最後の試行の結果。結果がなければ null。</param>
    /// <param name="startedAt">最後の試行の開始（DB の時刻）。</param>
    /// <param name="now">DB の今の時刻。</param>
    /// <param name="deadline">試行の期限（部品の上限 + 差）。</param>
    /// <param name="sameDayVisitSubmittedElsewhere">同じ患者・同じ日・同じ診療科の来院の登録が別の受付にある。この受付に送信がないときだけ使う。</param>
    public static BillingLinkStatusView Decide(
        string? mode, string? outcome, DateTimeOffset? startedAt, DateTimeOffset now, TimeSpan deadline, bool sameDayVisitSubmittedElsewhere,
        IReadOnlyList<string>? differentItems = null, string? unknownCause = null, string? errorCode = null, IReadOnlyList<string>? partialRegistered = null)
    {
        if (mode is null)
        {
            return sameDayVisitSubmittedElsewhere ? BillingLinkStatusView.NotSubmittedSameDayVisitSubmittedElsewhere() : BillingLinkStatusView.NotSubmitted(false);
        }

        if (outcome is null)
        {
            var started = startedAt ?? throw new InvalidOperationException("試行の開始の時刻がありません。");
            return now < started + deadline ? BillingLinkStatusView.Sending() : BillingLinkStatusView.Unknown();
        }

        return (mode, outcome) switch
        {
            (_, Outcomes.NotDelivered or Outcomes.NotFound) => BillingLinkStatusView.NotSubmitted(true),
            (AttemptModes.Send, Outcomes.Accepted) => BillingLinkStatusView.Accepted(),
            // 警告つき受理・一部だけ登録（billing-medical-data.md 6.3）。符号・残った部分は DB の CHECK が守る。
            (AttemptModes.Send, Outcomes.AcceptedWithWarning) => BillingLinkStatusView.AcceptedWithWarning(
                errorCode ?? throw new InvalidOperationException("警告つき受理に警告の符号がありません（DB の CHECK が止めるはずの組）。")),
            (AttemptModes.Send, Outcomes.Partial) => BillingLinkStatusView.Partial(
                partialRegistered ?? throw new InvalidOperationException("一部だけ登録に残った部分がありません（DB の CHECK が止めるはずの組）。")),
            (AttemptModes.Inquire, Outcomes.Found) => BillingLinkStatusView.Accepted(),
            // 相違（billing-link-m3.md 6.3）：照会で内容の違う受付が見つかった。受理と読まない。違う項目は DB の CHECK が1つ以上を守る。
            (AttemptModes.Inquire, Outcomes.FoundDifferent) => BillingLinkStatusView.Conflict(
                differentItems ?? throw new InvalidOperationException("相違の結果に違う項目がありません（DB の CHECK が止めるはずの組）。")),
            (AttemptModes.Send, Outcomes.Rejected) => BillingLinkStatusView.Rejected(BillingRejectionCategory.BusinessError),
            (AttemptModes.Send, Outcomes.AuthFailure) => BillingLinkStatusView.Rejected(BillingRejectionCategory.AuthFailure),
            (AttemptModes.Send, Outcomes.OtherTerminalInUse) => BillingLinkStatusView.Rejected(BillingRejectionCategory.OtherTerminalInUse),
            (_, Outcomes.Unknown) => BillingLinkStatusView.Unknown(unknownCause),
            _ => throw new InvalidOperationException("試行の種類と結果の組が表にありません（DB の CHECK が止めるはずの組）。"),
        };
    }

    public static string StatusCode(BillingLinkStatus status) => status switch
    {
        BillingLinkStatus.NotSubmitted => "not_submitted",
        BillingLinkStatus.Sending => "sending",
        BillingLinkStatus.Accepted => "accepted",
        BillingLinkStatus.Rejected => "rejected",
        BillingLinkStatus.Unknown => "unknown",
        BillingLinkStatus.Conflict => "conflict",
        BillingLinkStatus.AcceptedWithWarning => "accepted_with_warning",
        BillingLinkStatus.Partial => "partial",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    public static string? RejectionCode(BillingRejectionCategory? category) => category switch
    {
        null => null,
        BillingRejectionCategory.BusinessError => "business_error",
        BillingRejectionCategory.AuthFailure => "auth_failure",
        BillingRejectionCategory.OtherTerminalInUse => "other_terminal_in_use",
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, null),
    };

    public static string CauseCode(UnknownCause cause) => cause switch
    {
        UnknownCause.Timeout => "timeout",
        UnknownCause.DuplicateSuspected => "duplicate_suspected",
        UnknownCause.AdapterFault => "adapter_fault",
        UnknownCause.MalformedResponse => "malformed_response",
        UnknownCause.Transport => "transport",
        UnknownCause.AmbiguousMatch => "ambiguous_match",
        UnknownCause.EncounterAlreadyLinked => "encounter_already_linked",
        UnknownCause.UnrecognizedWarning => "unrecognized_warning",
        _ => throw new ArgumentOutOfRangeException(nameof(cause), cause, null),
    };
}
