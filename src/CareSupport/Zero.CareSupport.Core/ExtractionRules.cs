namespace Zero.CareSupport.Core;

/// <summary>1人の患者についての判定の結果（docs/specs/care-followup.md 6.1 の5）。</summary>
public enum DecisionOutcome
{
    /// <summary>新しい作業を作る。</summary>
    Create,

    /// <summary>条件に当たるが、開いた作業がある（already_open）。</summary>
    AlreadyOpen,

    /// <summary>条件に当たるが、閉じた作業と同じ事実のままなので作らない（閉じた後も条件に当たり続けている。S27）。</summary>
    Suppressed,

    /// <summary>条件に当たらない。</summary>
    NotMatching,

    /// <summary>対象外（使われていない記録・死亡）。</summary>
    OutOfScope,
}

/// <summary>判定の結果。</summary>
/// <param name="Outcome">結果。</param>
/// <param name="Triggers">条件に当たったときの理由（当たらなければ空）。</param>
/// <param name="Fingerprint">いまの事実の指紋（作業を作るときに残す。6.4節）。</param>
/// <param name="OpenTaskState">開いた作業があるときの、その作業の見え方（6.6節）。</param>
public sealed record PatientDecision(DecisionOutcome Outcome, IReadOnlyList<Trigger> Triggers, string Fingerprint, MatchState OpenTaskState);

/// <summary>
/// 受診中断の抽出の判定（6.2〜6.4節）。事務的な事実（日付・状態・区分・参照）だけで判定する。病名・検査値・処方・年齢・性別は使わない（F-23）。
/// 今日の日付（日本時間）は引数で受け取る（時刻の取得に依存しない）。
/// </summary>
public static class ExtractionRules
{
    /// <summary>連携元を遡って読む期間（4.2節。最終受診からの期間の条件の値の上限 365 日より長くする）。</summary>
    public const int LookbackDays = 400;

    /// <summary>日数の設定の上限（7.1節）。</summary>
    public const int MaxDays = 365;

    private static readonly HashSet<AppointmentState> CountedAppointmentStates =
    [
        AppointmentState.Pending, AppointmentState.Booked, AppointmentState.Arrived, AppointmentState.CheckedIn, AppointmentState.Fulfilled, AppointmentState.NoShow,
    ];

    private static readonly HashSet<EncounterState> CountedEncounterStates =
    [
        EncounterState.Arrived, EncounterState.Triaged, EncounterState.InProgress, EncounterState.OnLeave, EncounterState.Finished,
    ];

    /// <summary>数える予定か（6.2節。proposed・cancelled・entered-in-error・waitlist を数えない。来院せず（noshow）は数える。HZ-201）。</summary>
    public static bool IsCountedAppointment(AppointmentFact appointment)
    {
        ArgumentNullException.ThrowIfNull(appointment);
        return CountedAppointmentStates.Contains(appointment.State);
    }

    /// <summary>数える受診か（6.2節。状態と、設定の区分。診療科では絞らない）。</summary>
    public static bool IsCountedEncounter(EncounterFact encounter, IReadOnlySet<string> visitClasses)
    {
        ArgumentNullException.ThrowIfNull(encounter);
        ArgumentNullException.ThrowIfNull(visitClasses);
        return CountedEncounterStates.Contains(encounter.State) && encounter.VisitClass is { } visitClass && visitClasses.Contains(visitClass);
    }

    /// <summary>
    /// 1人の患者を判定する。
    /// </summary>
    /// <param name="today">今日（日本時間の日付）。</param>
    /// <param name="settings">有効な設定。</param>
    /// <param name="patient">患者の事実。</param>
    /// <param name="appointments">予定（遡る期間の分）。</param>
    /// <param name="encounters">受診（遡る期間の分）。</param>
    /// <param name="hasOpenTask">同じ患者・同じ種類の開いた作業があるか。</param>
    /// <param name="lastClosed">同じ台帳の登録・同じ種類の一番新しい閉じた作業（登録し直した患者で、前の登録の作業を渡さない。#1019）。</param>
    public static PatientDecision Decide(
        DateOnly today, ExtractionSettings settings, PatientFacts patient, IReadOnlyList<AppointmentFact> appointments, IReadOnlyList<EncounterFact> encounters,
        bool hasOpenTask, ClosedTaskInfo? lastClosed)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(patient);
        ArgumentNullException.ThrowIfNull(appointments);
        ArgumentNullException.ThrowIfNull(encounters);

        var countedVisits = encounters.Where(e => IsCountedEncounter(e, settings.VisitClasses)).ToList();
        var fingerprint = Fingerprint(appointments, countedVisits);
        if (!patient.Active || patient.Deceased)
        {
            return new PatientDecision(DecisionOutcome.OutOfScope, [], fingerprint, MatchState.OutOfScope);
        }

        var triggers = Triggers(today, settings, appointments, countedVisits);
        if (triggers.Count == 0)
        {
            return new PatientDecision(DecisionOutcome.NotMatching, [], fingerprint, MatchState.NoLongerMatching);
        }

        if (hasOpenTask)
        {
            return new PatientDecision(DecisionOutcome.AlreadyOpen, triggers, fingerprint, MatchState.Matching);
        }

        return new PatientDecision(ShouldCreate(today, settings, fingerprint, lastClosed) ? DecisionOutcome.Create : DecisionOutcome.Suppressed, triggers, fingerprint, MatchState.Matching);
    }

    /// <summary>閉じた作業の後に、新しい作業を作るか（6.4節の表）。</summary>
    private static bool ShouldCreate(DateOnly today, ExtractionSettings settings, string fingerprint, ClosedTaskInfo? lastClosed)
    {
        if (lastClosed is null || lastClosed.Status == CareTaskStatus.Cancelled || lastClosed.RetractedAfterClose)
        {
            return true; // 取消は「対応が要らない」という意味を持たない（HZ-203、S26）。閉じた後の誤記の印は取消と同じ扱い
        }

        if (!string.Equals(lastClosed.CreatedFingerprint, fingerprint, StringComparison.Ordinal))
        {
            return true; // 事実が変わった（CASE-02-v4 など）
        }

        return settings.RepickAfterCloseDays is { } days && today.DayNumber - lastClosed.ClosedOn.DayNumber >= days;
    }

    /// <summary>当たった条件の理由（C1・C2。6.3節）。1人が両方に当たれば2行。</summary>
    private static List<Trigger> Triggers(DateOnly today, ExtractionSettings settings, IReadOnlyList<AppointmentFact> appointments, List<EncounterFact> countedVisits)
    {
        var result = new List<Trigger>();
        var counted = appointments.Where(IsCountedAppointment).ToList();
        if (counted.Any(a => a.StartDate > today))
        {
            return result; // 先の予定がある（診療科では絞らない。6.2節の限界）
        }

        if (settings.OverdueDays is { } overdue)
        {
            var last = counted.Where(a => a.StartDate <= today).OrderByDescending(a => a.Start).ThenByDescending(a => a.Ref.Value, StringComparer.Ordinal).FirstOrDefault();
            if (last is not null && !IsFulfilled(last, countedVisits, settings.EarlyWindowDays ?? 0))
            {
                var elapsed = today.DayNumber - last.StartDate.DayNumber;
                if (elapsed >= overdue)
                {
                    result.Add(new Trigger(ConditionKind.AppointmentOverdue, ReferenceBasis.Appointment, last.Ref, last.StartDate, overdue, elapsed));
                }
            }
        }

        if (settings.SinceLastVisitDays is { } sinceLastVisit)
        {
            var lastVisit = countedVisits.Where(e => e.StartDate <= today).OrderByDescending(e => e.Start).ThenByDescending(e => e.Ref.Value, StringComparer.Ordinal).FirstOrDefault();
            if (lastVisit is null)
            {
                // 遡る期間の中に数える受診がない：少なくとも400日たったとみなし、すぐに拾う（設定の上限は365日なので必ず当たる）
                result.Add(new Trigger(ConditionKind.SinceLastVisit, ReferenceBasis.NoVisitInLookback, null, today.AddDays(-LookbackDays), sinceLastVisit, LookbackDays));
            }
            else
            {
                var elapsed = today.DayNumber - lastVisit.StartDate.DayNumber;
                if (elapsed >= sinceLastVisit)
                {
                    result.Add(new Trigger(ConditionKind.SinceLastVisit, ReferenceBasis.LastVisit, lastVisit.Ref, lastVisit.StartDate, sinceLastVisit, elapsed));
                }
            }
        }

        return result;
    }

    /// <summary>
    /// 予定を果たした受診があるか（6.2節）。その予定を参照する数える受診があるか、予定の日から前倒しの許容を引いた日以後に始まった数える受診がある。
    /// 予定が fulfilled でも、果たした受診がなければ果たしていない（E2 の S21）。
    /// </summary>
    private static bool IsFulfilled(AppointmentFact appointment, List<EncounterFact> countedVisits, int earlyWindowDays) =>
        countedVisits.Any(e => e.AppointmentSourceIds.Contains(appointment.SourceId, StringComparer.Ordinal)
            || e.StartDate >= appointment.StartDate.AddDays(-earlyWindowDays));

    /// <summary>
    /// 事実の指紋（6.4節）：最後の数える受診の参照と、最後の予定（状態を問わない）の参照と状態をつないだ文字列。
    /// 「最後」は開始日時の遅い順、同じなら参照の文字列の順の大きい方。なければ空の印。
    /// </summary>
    public static string Fingerprint(IReadOnlyList<AppointmentFact> appointments, IReadOnlyList<EncounterFact> countedVisits)
    {
        ArgumentNullException.ThrowIfNull(appointments);
        ArgumentNullException.ThrowIfNull(countedVisits);
        var lastVisit = countedVisits.OrderByDescending(e => e.Start).ThenByDescending(e => e.Ref.Value, StringComparer.Ordinal).FirstOrDefault();
        var lastAppointment = appointments.OrderByDescending(a => a.Start).ThenByDescending(a => a.Ref.Value, StringComparer.Ordinal).FirstOrDefault();
        var visitPart = lastVisit is null ? "-" : lastVisit.Ref.Value;
        var appointmentPart = lastAppointment is null ? "-" : $"{lastAppointment.Ref.Value}:{lastAppointment.State}";
        return $"v={visitPart}|a={appointmentPart}";
    }
}
