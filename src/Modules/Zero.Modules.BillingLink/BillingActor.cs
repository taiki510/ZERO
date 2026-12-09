using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Reception;

namespace Zero.Modules.BillingLink;

/// <summary>台帳の行の主体の種類（ADR-0038 決定4、docs/specs/billing-automation.md 8.2）。DB の CHECK と同じ符号。</summary>
internal static class BillingActorKinds
{
    public const string Staff = "staff";

    /// <summary>医師の確定と同時の送信（8節）。</summary>
    public const string AutoOnFinalize = "auto_on_finalize";

    /// <summary>「他端末使用中」の自動の送り直し（7節）。</summary>
    public const string AutoTerminalBusyResend = "auto_terminal_busy_resend";

    /// <summary>照合の定時実行（10節。照合の実行の表の initiator）。</summary>
    public const string Scheduled = "scheduled";
}

/// <summary>台帳の行を書く主体：職員（<see cref="StaffId"/> あり）か、自動の種類（職員なし）。</summary>
internal readonly record struct BillingActor(string Kind, StaffId? Staff)
{
    public static BillingActor OfStaff(StaffId staff) => new(BillingActorKinds.Staff, staff);

    public static BillingActor Automatic(string kind) => new(kind, null);

    public bool IsStaff => Staff is not null;

    /// <summary>受付の遷移を書かせるときの主体（自動の種類は Reception に持ち込まず system にする。ADR-0038 決定4）。</summary>
    public EncounterTransitionActor Transition => Staff is { } staff ? EncounterTransitionActor.Staff(staff) : EncounterTransitionActor.System;

    /// <summary>DB の職員の列に入れる値（自動なら NULL）。</summary>
    public object DbStaff => Staff is { } staff ? staff.Value : DBNull.Value;
}

/// <summary>
/// 背景の処理の自動の送り直しが、受付のロックを取った後に確かめ直す前提（billing-automation.md 6.3・7.2）：最大の世代の送信がこの送信で、
/// その最後の試行の番号が <paramref name="AttemptNumber"/> で、結果が「他端末使用中」。
/// </summary>
internal sealed record ResendExpectation(BillingSubmissionId Submission, int AttemptNumber);

/// <summary>
/// 今の範囲の会計連携の操作の主体（要求ごと・背景の処理の範囲ごと）。職員の要求では今の利用者の職員、背景の処理の範囲では
/// <see cref="UseAutomatic"/> で決めた自動の種類。背景の処理の範囲の外で自動の種類を使うこと、背景の処理の範囲で職員として書くことはできない（ADR-0038 決定4）。
/// </summary>
internal sealed class BillingActorContext(ICurrentUser user, BackgroundExecution background)
{
    private string? _automatic;

    /// <summary>自動の送り直しの前提（自動の送り直しのときだけ）。</summary>
    public ResendExpectation? Expectation { get; private set; }

    public bool IsAutomatic => _automatic is not null;

    /// <summary>この範囲の次の操作を、自動の種類の主体で行う（背景の処理の範囲でだけ）。</summary>
    public void UseAutomatic(string kind, ResendExpectation? expectation = null)
    {
        if (!background.IsActive || user.IsAuthenticated)
        {
            throw new InvalidOperationException("背景の処理の範囲の外で、自動の主体を使おうとしました。");
        }

        _automatic = kind;
        Expectation = expectation;
    }

    /// <summary>自動の主体の指定を外す（背景の処理が1件の操作を終えたとき）。</summary>
    public void Clear()
    {
        _automatic = null;
        Expectation = null;
    }

    public BillingActor Current =>
        _automatic is { } kind ? BillingActor.Automatic(kind)
        : !background.IsActive && user.StaffId is { } staff ? BillingActor.OfStaff(staff)
        : throw new InvalidOperationException("職員でない利用者が会計連携の操作を呼びました。");
}
