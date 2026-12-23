namespace Zero.CareSupport.Core;

/// <summary>予定の状態（FHIR R4 の Appointment.status）。</summary>
public enum AppointmentState
{
    Proposed,
    Pending,
    Booked,
    Arrived,
    Fulfilled,
    Cancelled,
    NoShow,
    EnteredInError,
    CheckedIn,
    Waitlist,
}

/// <summary>予定の状態を、API の応答に出す FHIR R4 の符号（Appointment.status の値）に戻す。</summary>
public static class AppointmentStates
{
    public static string FhirCode(this AppointmentState state) => state switch
    {
        AppointmentState.Proposed => "proposed",
        AppointmentState.Pending => "pending",
        AppointmentState.Booked => "booked",
        AppointmentState.Arrived => "arrived",
        AppointmentState.Fulfilled => "fulfilled",
        AppointmentState.Cancelled => "cancelled",
        AppointmentState.NoShow => "noshow",
        AppointmentState.EnteredInError => "entered-in-error",
        AppointmentState.CheckedIn => "checked-in",
        AppointmentState.Waitlist => "waitlist",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "知らない予定の状態です"),
    };
}

/// <summary>受診の状態（FHIR R4 の Encounter.status）。</summary>
public enum EncounterState
{
    Planned,
    Arrived,
    Triaged,
    InProgress,
    OnLeave,
    Finished,
    Cancelled,
    EnteredInError,
    Unknown,
}

/// <summary>
/// 患者の事務的な事実（docs/specs/care-followup.md 4.2節）。抽出の判定には使われていない・死亡だけを使う。
/// 病名・検査値・処方・年齢・性別は持たない（F-23。CASE-02-S4）。
/// </summary>
/// <param name="Active">連携元で使われている記録か（FHIR の Patient.active。ないときは使われているとみなす）。</param>
/// <param name="Deceased">死亡の記録があるか。</param>
public sealed record PatientFacts(bool Active, bool Deceased);

/// <summary>
/// 予定ごとの事務的な事実。日付は日本時間の日付（E2 の S20）。
/// </summary>
/// <param name="Ref">業務上の識別子か「id:」付きの論理ID。</param>
/// <param name="SourceId">連携元の論理ID（受診の appointment の参照と照らすため）。</param>
/// <param name="State">状態。</param>
/// <param name="StartDate">開始の日（日本時間）。</param>
/// <param name="Start">開始の日時。</param>
/// <param name="CancelReason">取り消しの理由の表示（画面にだけ出す）。</param>
public sealed record AppointmentFact(SourceRef Ref, string SourceId, AppointmentState State, DateOnly StartDate, DateTimeOffset Start, string? CancelReason);

/// <summary>受診ごとの事務的な事実。日付は日本時間の日付。</summary>
/// <param name="Ref">業務上の識別子か「id:」付きの論理ID。</param>
/// <param name="State">状態。</param>
/// <param name="VisitClass">区分（Encounter.class のコード。AMB・VR・HH など）。</param>
/// <param name="StartDate">開始の日（日本時間）。</param>
/// <param name="Start">開始の日時。</param>
/// <param name="AppointmentSourceIds">この受診が果たした予定の論理ID（Encounter.appointment の参照）。</param>
public sealed record EncounterFact(SourceRef Ref, EncounterState State, string? VisitClass, DateOnly StartDate, DateTimeOffset Start, IReadOnlyList<string> AppointmentSourceIds)
{
    /// <summary>連携元の論理ID（検査の指示を出した受診の参照と照らすため。missed-lab-follow-up.md 2.2）。</summary>
    public string? SourceId { get; init; }
}

/// <summary>
/// 抽出の設定（そのときの有効な値。7.1節）。null は「使わない」。日数の値そのものは医学的な判断を含むので、ここでは決めない。
/// </summary>
public sealed record ExtractionSettings(int? OverdueDays, int? SinceLastVisitDays, int? EarlyWindowDays, int? RepickAfterCloseDays, IReadOnlySet<string> VisitClasses)
{
    /// <summary>検査の日から結果がないまま何日たったら拾うか（C3。missed-lab-follow-up.md 5.1）。null は「使わない」。</summary>
    public int? LabOverdueDays { get; init; }

    /// <summary>受診中断の条件（C1・C2）のどちらかを使っているか。使っていなければ、受診中断の作業の印・件数・「閉じた後も」に触らない（missed-lab-follow-up.md 5.4）。</summary>
    public bool VisitConditionInUse => OverdueDays is not null || SinceLastVisitDays is not null;

    /// <summary>条件が1つも使われていないか（6.1 の1。連携元を読まない）。</summary>
    public bool NoConditionInUse => !VisitConditionInUse && LabOverdueDays is null;
}

/// <summary>同じ台帳の登録・同じ種類の一番新しい閉じた作業（6.4節。登録をまたいで選ばない。#1019）。</summary>
/// <param name="Status">閉じた状態（Done か Cancelled）。</param>
/// <param name="ClosedOn">閉じた日（日本時間）。</param>
/// <param name="CreatedFingerprint">作ったときの事実の指紋。</param>
/// <param name="RetractedAfterClose">閉じた後に、その作業の連絡に誤記の印が付いたか。</param>
public sealed record ClosedTaskInfo(CareTaskStatus Status, DateOnly ClosedOn, string CreatedFingerprint, bool RetractedAfterClose);

/// <summary>拾った理由（care.task_trigger の1行）。</summary>
public sealed record Trigger(ConditionKind Condition, ReferenceBasis Basis, SourceRef? Reference, DateOnly ReferenceDate, int ThresholdDays, int ElapsedDays);
