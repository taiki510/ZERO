using System.Text.RegularExpressions;

namespace Zero.CareSupport.Core;

/// <summary>
/// 連携元の患者の業務上の識別子（FHIR の Patient.identifier の system と value。本体なら患者番号）。docs/specs/care-followup.md 5.1節。
/// 本体の患者の内部ID（PatientId）とは別の型で、取り違えて渡せない。文字の種類と長さを境界で限る（10節の未決のうち #273 で入れる分。
/// FHIR の検索の値で意味を持つカンマ・縦棒・ドル記号・逆斜線を通さない）。値（患者番号）はログ・例外の文言に出さない。
/// </summary>
public readonly partial record struct SourcePatientKey
{
    public const int SystemMaxLength = 200;
    public const int ValueMaxLength = 64;

    private SourcePatientKey(string system, string value)
    {
        System = system;
        Value = value;
    }

    public string System { get; }

    public string Value { get; }

    /// <summary>形を確かめて作る。system は http(s) の絶対 URI か urn:oid:、value は英数字と「-」「_」「.」だけ（先頭は英数字）。</summary>
    public static bool TryCreate(string? system, string? value, out SourcePatientKey key)
    {
        key = default;
        if (system is null || value is null || system.Length > SystemMaxLength || !SystemPattern().IsMatch(system) || !ValuePattern().IsMatch(value))
        {
            return false;
        }

        key = new SourcePatientKey(system, value);
        return true;
    }

    /// <summary>DB に保存した値を読む（DB の CHECK で形が守られている）。形が崩れていれば例外。</summary>
    public static SourcePatientKey FromStored(string system, string value) =>
        TryCreate(system, value, out var key) ? key : throw new InvalidOperationException("保存された患者の鍵の形が正しくありません。");

    /// <summary>値を出さない（ログ・例外の文言に患者番号を出さないため）。</summary>
    public override string ToString() => "SourcePatientKey(***)";

    [GeneratedRegex("^(https?://[A-Za-z0-9._~:/?#\\[\\]@!&'()*+;=%-]+|urn:oid:[0-9]+(\\.[0-9]+)*)$")]
    private static partial Regex SystemPattern();

    [GeneratedRegex("^[0-9A-Za-z][0-9A-Za-z._-]{0,63}$")]
    private static partial Regex ValuePattern();
}

/// <summary>
/// 連携元の予定・受診の参照（業務上の識別子の値か、それがないときは「id:」を頭に付けた論理ID）。5.1節。
/// 抽出の根拠と、閉じたときの予定の結び付けにだけ使う。
/// </summary>
public readonly partial record struct SourceRef
{
    public const int MaxLength = 128;

    private SourceRef(string value) => Value = value;

    public string Value { get; }

    public static bool TryCreate(string? value, out SourceRef sourceRef)
    {
        sourceRef = default;
        if (value is null || !Pattern().IsMatch(value))
        {
            return false;
        }

        sourceRef = new SourceRef(value);
        return true;
    }

    public static SourceRef FromStored(string value) =>
        TryCreate(value, out var sourceRef) ? sourceRef : throw new InvalidOperationException("保存された参照の形が正しくありません。");

    public override string ToString() => Value;

    [GeneratedRegex("^[0-9A-Za-z][0-9A-Za-z:._-]{0,127}$")]
    private static partial Regex Pattern();
}

/// <summary>作業の種類（5.1節）。</summary>
public enum CareTaskKind
{
    /// <summary>受診中断の追跡（#273）。</summary>
    MissedVisitFollowUp,

    /// <summary>検査の結果がない指示の追跡（docs/specs/missed-lab-follow-up.md。#562）。</summary>
    MissedLabFollowUp,
}

/// <summary>作業の状態（5.1節）。閉じた作業（Done・Cancelled）は開いた状態に戻さない。</summary>
public enum CareTaskStatus
{
    Open,
    Done,
    Cancelled,
}

/// <summary>対応済みで閉じたときの結果（5.1節）。</summary>
public enum TaskOutcome
{
    AppointmentBooked,
    Transferred,
    Unreachable,
    Other,

    /// <summary>受診を確かめた（使えるときは <see cref="ExtractionRules.VisitConfirmable"/> が決める。12.11 の7、next-visit-follow-up.md 5.5）。</summary>
    VisitConfirmed,

    /// <summary>本人が受診を望まない（メモ必須。12.11 の7）。</summary>
    Declined,

    /// <summary>結果を確かめた・指示が取り消された（検査漏れの作業で、理由の指示がすべて済んだと抽出が確かめたときだけ。missed-lab-follow-up.md 5.5）。</summary>
    LabResolved,
}

/// <summary>取消の理由（5.2節）。</summary>
public enum TaskCancelReason
{
    CreatedInError,
    Duplicate,
    Other,
}

/// <summary>抽出の条件（6.3節、missed-lab-follow-up.md 5.1）。どれも事務的な条件（F-23）。</summary>
public enum ConditionKind
{
    /// <summary>C1 予定の超過。</summary>
    AppointmentOverdue,

    /// <summary>C2 最終受診からの期間。</summary>
    SinceLastVisit,

    /// <summary>C3 検査の結果なし（指示と結果の有無・日付だけ。検査の名前・値は使わない。ADR-0060）。</summary>
    LabOrderWithoutResult,

    /// <summary>C4 次回の目安を過ぎたのに予約がない（docs/specs/next-visit-follow-up.md 5.1。目安の日・状態と予定の有無だけ。ADR-0064）。作業の種類は受診中断のまま。</summary>
    NextVisitUnbooked,
}

/// <summary>拾った理由の基準（5.2節の care.task_trigger.reference_basis）。</summary>
public enum ReferenceBasis
{
    /// <summary>C1 の基準の予定。</summary>
    Appointment,

    /// <summary>C2 の最後の受診。</summary>
    LastVisit,

    /// <summary>C2 で、遡る期間の中に数える受診がない。</summary>
    NoVisitInLookback,

    /// <summary>C3 の検査の指示。日付は基準の日（検査の日、または次に受診した日）。</summary>
    LabOrder,

    /// <summary>C4 の次回の目安。日付は目安の日。</summary>
    NextVisitGuide,
}

/// <summary>管理の種類（5.1節）。#273 では糖尿病だけ。</summary>
public enum CareProgram
{
    Diabetes,
}

/// <summary>台帳の登録の状態。</summary>
public enum EnrollmentStatus
{
    Active,
    Ended,
}

/// <summary>台帳の登録を終えた理由（5.2節）。</summary>
public enum EnrollmentEndReason
{
    Transferred,
    Deceased,
    Other,
}

/// <summary>台帳の登録の、連携元での状態（6.7節）。</summary>
public enum SourceState
{
    Readable,
    NotFound,
    Ambiguous,
    Inactive,
    Deceased,
    KeySystemMismatch,
    Malformed,

    /// <summary>連携元の患者の生年月日が、登録のときに確かめた日（identity_birth_date）と違う（別の人を指している可能性。6.7節の本人の照らし）。</summary>
    IdentityMismatch,

    /// <summary>登録に本人の確かめの記録（identity_birth_date）がない（列を足す移行より前の登録。6.7節）。</summary>
    IdentityUnconfirmed,
}

/// <summary>開いた作業の見え方（6.6節）。</summary>
public enum MatchState
{
    Matching,
    NoLongerMatching,
    OutOfScope,
    Unreadable,
}

/// <summary>割当の種類（5.2節）。</summary>
public enum AssignmentKind
{
    /// <summary>担当なしから。</summary>
    Assign,

    /// <summary>担当から担当へ。</summary>
    Handoff,

    /// <summary>抽出のときに主担当へ。</summary>
    Auto,
}

/// <summary>連絡の方法（5.2節。仮の一覧。M5 の要求で analyst が確かめる）。</summary>
public enum ContactMethod
{
    Phone,
    Letter,
    InPerson,
    Other,
}

/// <summary>連絡の結果（5.2節。仮の一覧）。</summary>
public enum ContactResult
{
    Reached,
    NotReached,
    MessageLeft,
    WrongNumber,
    Other,
}

/// <summary>
/// 列挙の値と、DB・API で使う文字列の符号の対応（5.1・5.2節の CHECK と同じ符号）。符号の一覧はここだけに書き、DB の CHECK もここから作る。
/// </summary>
public static class CareCodes
{
    private static readonly Dictionary<Type, (Enum Value, string Code)[]> Tables = new()
    {
        [typeof(CareTaskKind)] = [(CareTaskKind.MissedVisitFollowUp, "missed_visit_follow_up"), (CareTaskKind.MissedLabFollowUp, "missed_lab_follow_up")],
        [typeof(CareTaskStatus)] = [(CareTaskStatus.Open, "open"), (CareTaskStatus.Done, "done"), (CareTaskStatus.Cancelled, "cancelled")],
        [typeof(TaskOutcome)] =
        [
            (TaskOutcome.AppointmentBooked, "appointment_booked"), (TaskOutcome.Transferred, "transferred"),
            (TaskOutcome.Unreachable, "unreachable"), (TaskOutcome.Other, "other"),
            (TaskOutcome.VisitConfirmed, "visit_confirmed"), (TaskOutcome.Declined, "declined"), (TaskOutcome.LabResolved, "lab_resolved"),
        ],
        [typeof(TaskCancelReason)] = [(TaskCancelReason.CreatedInError, "created_in_error"), (TaskCancelReason.Duplicate, "duplicate"), (TaskCancelReason.Other, "other")],
        [typeof(ConditionKind)] = 
        [
            (ConditionKind.AppointmentOverdue, "appointment_overdue"), (ConditionKind.SinceLastVisit, "since_last_visit"),
            (ConditionKind.LabOrderWithoutResult, "lab_order_without_result"), (ConditionKind.NextVisitUnbooked, "next_visit_unbooked"),
        ],
        [typeof(ReferenceBasis)] = 
        [
            (ReferenceBasis.Appointment, "appointment"), (ReferenceBasis.LastVisit, "last_visit"), (ReferenceBasis.NoVisitInLookback, "no_visit_in_lookback"),
            (ReferenceBasis.LabOrder, "lab_order"), (ReferenceBasis.NextVisitGuide, "next_visit_guide"),
        ],
        [typeof(TaskMetric)] =
        [
            (TaskMetric.Created, "created"), (TaskMetric.OpenAtEnd, "open_at_end"), (TaskMetric.NeverAssignedAtEnd, "never_assigned_at_end"),
            (TaskMetric.NeverContactedAtEnd, "never_contacted_at_end"), (TaskMetric.Done, "done"), (TaskMetric.Cancelled, "cancelled"),
        ],
        [typeof(RunResult)] = [(RunResult.Completed, "completed"), (RunResult.NoCondition, "no_condition"), (RunResult.SourceFailed, "source_failed")],
        [typeof(CareProgram)] = [(CareProgram.Diabetes, "diabetes")],
        [typeof(EnrollmentStatus)] = [(EnrollmentStatus.Active, "active"), (EnrollmentStatus.Ended, "ended")],
        [typeof(EnrollmentEndReason)] = [(EnrollmentEndReason.Transferred, "transferred"), (EnrollmentEndReason.Deceased, "deceased"), (EnrollmentEndReason.Other, "other")],
        [typeof(SourceState)] =
        [
            (SourceState.Readable, "readable"), (SourceState.NotFound, "not_found"), (SourceState.Ambiguous, "ambiguous"), (SourceState.Inactive, "inactive"),
            (SourceState.Deceased, "deceased"), (SourceState.KeySystemMismatch, "key_system_mismatch"), (SourceState.Malformed, "malformed"),
            (SourceState.IdentityMismatch, "identity_mismatch"), (SourceState.IdentityUnconfirmed, "identity_unconfirmed"),
        ],
        [typeof(MatchState)] = [(MatchState.Matching, "matching"), (MatchState.NoLongerMatching, "no_longer_matching"), (MatchState.OutOfScope, "out_of_scope"), (MatchState.Unreadable, "unreadable")],
        [typeof(AssignmentKind)] = [(AssignmentKind.Assign, "assign"), (AssignmentKind.Handoff, "handoff"), (AssignmentKind.Auto, "auto")],
        [typeof(ContactMethod)] = [(ContactMethod.Phone, "phone"), (ContactMethod.Letter, "letter"), (ContactMethod.InPerson, "in_person"), (ContactMethod.Other, "other")],
        [typeof(ContactResult)] =
        [
            (ContactResult.Reached, "reached"), (ContactResult.NotReached, "not_reached"), (ContactResult.MessageLeft, "message_left"),
            (ContactResult.WrongNumber, "wrong_number"), (ContactResult.Other, "other"),
        ],
    };

    /// <summary>列挙の値の符号。</summary>
    public static string Code<TEnum>(TEnum value)
        where TEnum : struct, Enum
    {
        foreach (var (candidate, code) in Tables[typeof(TEnum)])
        {
            if (candidate.Equals(value))
            {
                return code;
            }
        }

        throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>符号を読む。一覧にない符号は false（境界で 400 にする）。</summary>
    public static bool TryParse<TEnum>(string? code, out TEnum value)
        where TEnum : struct, Enum
    {
        foreach (var (candidate, known) in Tables[typeof(TEnum)])
        {
            if (string.Equals(known, code, StringComparison.Ordinal))
            {
                value = (TEnum)candidate;
                return true;
            }
        }

        value = default;
        return false;
    }

    /// <summary>DB に保存した符号を読む（DB の CHECK で一覧の値に限られる）。</summary>
    public static TEnum Parse<TEnum>(string code)
        where TEnum : struct, Enum =>
        TryParse<TEnum>(code, out var value) ? value : throw new InvalidOperationException($"符号が一覧にありません（{typeof(TEnum).Name}）。");

    /// <summary>DB の CHECK に書く符号の一覧（'a','b'）。</summary>
    public static string SqlList<TEnum>()
        where TEnum : struct, Enum => string.Join(",", Tables[typeof(TEnum)].Select(t => $"'{t.Code}'"));
}
