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

/// <summary>開いた作業の印（6.6節、next-visit-follow-up.md 5.4・5.5節）。</summary>
/// <param name="State">last_match_state。</param>
/// <param name="VisitOrBookingFound">先の予定か、作業の後の受診があり、C1・C2 にはもう当たらないと確かめたか。</param>
public sealed record VisitTaskMarks(MatchState State, bool VisitOrBookingFound);

/// <summary>判定の結果。</summary>
/// <param name="Outcome">結果。</param>
/// <param name="Triggers">条件に当たったときの理由（当たらなければ空）。</param>
/// <param name="Fingerprint">いまの事実の指紋（作業を作るときに残す。6.4節）。</param>
/// <param name="Marks">開いた作業の印（開いた作業があるときだけ）。</param>
/// <param name="StillMatchingTaskId">「閉じた後も」の欄に出す、対応済みの作業（next-visit-follow-up.md 5.6節の表）。</param>
public sealed record PatientDecision(DecisionOutcome Outcome, IReadOnlyList<Trigger> Triggers, string Fingerprint, VisitTaskMarks? Marks, Guid? StillMatchingTaskId);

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
    /// 今日来るはずの予定があるか（6.3節。#1177）：今日の「数える予定」のうち、来院せず（noshow）でないもの。1つでもあれば、時刻を過ぎても、その日のうちは C2 で拾わない。
    /// 来院・受診済みの印だけで受診の記録がまだないものも含む（受診の記録ができなければ、翌日に拾う）。
    /// </summary>
    public static bool IsExpectedToday(DateOnly today, IReadOnlyList<AppointmentFact> appointments)
    {
        ArgumentNullException.ThrowIfNull(appointments);
        return appointments.Any(a => a.StartDate == today && a.State != AppointmentState.NoShow && IsCountedAppointment(a));
    }

    /// <summary>
    /// 1人の患者を判定する（6.2〜6.6節、docs/specs/next-visit-follow-up.md 5節）。
    /// </summary>
    /// <param name="today">今日（日本時間の日付）。</param>
    /// <param name="settings">有効な設定（受診中断の条件のどれかを使っているときだけ呼ぶ）。</param>
    /// <param name="patient">患者の事実。</param>
    /// <param name="appointments">予定（遡る期間の分）。</param>
    /// <param name="encounters">受診（遡る期間の分）。</param>
    /// <param name="guides">次回の目安。C4 を使っていなければ null（読まない）。使っていて対象の患者なら必ず渡す。</param>
    /// <param name="open">患者の開いた受診中断の作業（なければ null）。</param>
    /// <param name="closed">同じ台帳の登録の、閉じた受診中断の作業（登録し直した患者で、前の登録の作業を渡さない。#1019）。</param>
    public static PatientDecision Decide(
        DateOnly today, ExtractionSettings settings, PatientFacts patient, IReadOnlyList<AppointmentFact> appointments, IReadOnlyList<EncounterFact> encounters,
        NextVisitGuideFacts? guides, OpenVisitTask? open, IReadOnlyList<ClosedVisitTask> closed)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(patient);
        ArgumentNullException.ThrowIfNull(appointments);
        ArgumentNullException.ThrowIfNull(encounters);
        ArgumentNullException.ThrowIfNull(closed);

        var countedVisits = encounters.Where(e => IsCountedEncounter(e, settings.VisitClasses)).ToList();
        var fingerprint = Fingerprint(appointments, countedVisits);
        if (!patient.Active || patient.Deceased)
        {
            return new PatientDecision(DecisionOutcome.OutOfScope, [], fingerprint, open is null ? null : new VisitTaskMarks(MatchState.OutOfScope, false), null);
        }

        if (settings.NextVisitOverdueDays is not null && guides is null)
        {
            // 読まずに判定すると、目安を過ぎた患者を「当たらない」と見せる。
            throw new ArgumentException("次回の目安の条件を使っているのに、目安を渡していません。", nameof(guides));
        }

        var now = new Situation(today, settings, appointments, countedVisits, settings.NextVisitOverdueDays is null ? null : guides);
        var visitTriggers = now.VisitTriggers();
        var guideTrigger = settings.NextVisitOverdueDays is { } overdue ? NextVisitRules.TriggerOf(now.Standing!, overdue) : null;
        List<Trigger> triggers = guideTrigger is null ? visitTriggers : [.. visitTriggers, guideTrigger];
        if (open is not null)
        {
            var remaining = open.Reasons.Where(r => now.Remains(r, open.CreatedOn)).ToList();

            // 今日の予約だけで C2 に当たらない日は、来院が確かめられるまで、印も「受診を確かめた」も、当たっているときと同じに扱う（next-visit-follow-up.md 5.4・5.5、HZ-219）。
            var state = triggers.Count > 0 || remaining.Count > 0 || now.IsHeldForToday ? MatchState.Matching : MatchState.NoLongerMatching;
            var found = (now.HasUpcoming || now.VisitedSince(open.CreatedOn)) && visitTriggers.Count == 0 && !now.IsHeldForToday && remaining.All(r => r.Condition == ConditionKind.NextVisitUnbooked);
            return new PatientDecision(triggers.Count > 0 ? DecisionOutcome.AlreadyOpen : DecisionOutcome.NotMatching, triggers, fingerprint, new VisitTaskMarks(state, found), null);
        }

        if (triggers.Count == 0)
        {
            var lastClosed = Latest(closed);
            // 条件を使わなくした・日数を延ばした・取り直した予約にまた来なかっただけの患者を、欄から消さない（5.6節の表の3行目）。
            var still = lastClosed is { Status: CareTaskStatus.Done } && lastClosed.Reasons.Any(r => now.Remains(r, lastClosed.CreatedOn)) ? lastClosed.TaskId : (Guid?)null;
            return new PatientDecision(DecisionOutcome.NotMatching, [], fingerprint, null, still);
        }

        // 当たっている条件（C1・C2 と、C4）ごとに、片付けている対応済みの作業を探す。片付いていないものが1つでもあれば作る。
        var settlingVisit = visitTriggers.Count == 0 ? null : SettlingVisitTask(today, settings, fingerprint, closed);
        var settlingGuide = guideTrigger is null ? null : SettlingGuideTask(now, guideTrigger, closed);
        if ((visitTriggers.Count > 0 && settlingVisit is null) || (guideTrigger is not null && settlingGuide is null))
        {
            return new PatientDecision(DecisionOutcome.Create, triggers, fingerprint, null, null);
        }

        var shown = Latest(new[] { settlingVisit, settlingGuide }.OfType<ClosedVisitTask>())!;
        return new PatientDecision(DecisionOutcome.Suppressed, triggers, fingerprint, null, shown.TaskId);
    }

    /// <summary>
    /// 「受診を確かめた」で閉じられるか（next-visit-follow-up.md 5.5節の表）。閉じる操作と、一覧・詳細の visitConfirmable がこの1つを使う。
    /// </summary>
    /// <param name="kind">作業の種類。</param>
    /// <param name="hasGuideReason">次回の目安（C4）の理由があるか。</param>
    /// <param name="lastMatchState">最後の抽出の印。</param>
    /// <param name="visitOrBookingFound">最後の抽出で、先の予定か作業の後の受診を確かめたか。</param>
    public static bool VisitConfirmable(CareTaskKind kind, bool hasGuideReason, MatchState? lastMatchState, bool visitOrBookingFound) =>
        kind == CareTaskKind.MissedVisitFollowUp && (visitOrBookingFound || (!hasGuideReason && lastMatchState == MatchState.NoLongerMatching));

    private static ClosedVisitTask? Latest(IEnumerable<ClosedVisitTask> tasks) => tasks.OrderByDescending(t => t.ClosedAt).ThenByDescending(t => t.TaskId).FirstOrDefault();

    /// <summary>
    /// C1・C2 で当たっていることを片付けている作業（6.4節の表）。C1・C2 の理由を1つでも持つ作業のうち、最後に閉じたものだけで決める。片付いていなければ null。
    /// C4 だけで拾った作業は使わない：受診が作業より前にあると、その後に受診が途切れても事実の指紋が変わらず、二度と拾えなくなる（next-visit-follow-up.md 5.3、HZ-251）。
    /// </summary>
    private static ClosedVisitTask? SettlingVisitTask(DateOnly today, ExtractionSettings settings, string fingerprint, IReadOnlyList<ClosedVisitTask> closed)
    {
        var last = Latest(closed.Where(t => t.Reasons.Any(r => r.Condition != ConditionKind.NextVisitUnbooked)));
        if (last is null || last.Status == CareTaskStatus.Cancelled || last.RetractedAfterClose)
        {
            return null; // 取消は「対応が要らない」という意味を持たない（HZ-203、S26）。閉じた後の誤記の印は取消と同じ扱い
        }

        if (!string.Equals(last.CreatedFingerprint, fingerprint, StringComparison.Ordinal))
        {
            return null; // 事実が変わった（CASE-02-v4 など）
        }

        return RepickDaysPassed(today, settings, last) ? null : last;
    }

    private static bool RepickDaysPassed(DateOnly today, ExtractionSettings settings, ClosedVisitTask task) =>
        settings.RepickAfterCloseDays is { } days && today.DayNumber - task.ClosedOn.DayNumber >= days;

    /// <summary>
    /// いまの組（目安の参照と目安の日）を片付けている作業（next-visit-follow-up.md 5.3節）。同じ組を C4 の理由に持つ作業のうち、最後に閉じたものだけで決める。
    /// 片付いていなければ null。事実の指紋の違いは使わない（受診しただけの患者を、すぐに拾い直すため）。
    /// </summary>
    private static ClosedVisitTask? SettlingGuideTask(Situation now, Trigger current, IReadOnlyList<ClosedVisitTask> closed)
    {
        var last = Latest(closed.Where(t => t.Reasons.Any(r => IsPair(r, current.Reference!.Value.Value, current.ReferenceDate))));
        if (last is null || last.Status == CareTaskStatus.Cancelled || last.RetractedAfterClose || RepickDaysPassed(now.Today, now.Settings, last))
        {
            return null; // 5.3 の1〜3
        }

        if (last.Outcome == TaskOutcome.AppointmentBooked && !now.AppointmentStands(last.AppointmentRef))
        {
            return null; // 5.3 の4
        }

        if (last.Outcome == TaskOutcome.VisitConfirmed && !now.VisitedSince(last.CreatedOn))
        {
            return null; // 5.3 の5
        }

        return now.LastAppointmentWasLostSince(last.CreatedFingerprint) ? null : last; // 5.3 の6
    }

    private static bool IsPair(VisitReason reason, string reference, DateOnly targetDate) =>
        reason.Condition == ConditionKind.NextVisitUnbooked && string.Equals(reason.Reference, reference, StringComparison.Ordinal) && reason.ReferenceDate == targetDate;

    /// <summary>1人の患者の、いまの事実の見方。条件（C1・C2）、残っている理由、作業の後の受診を、同じ事実から決める。</summary>
    private sealed class Situation
    {
        private readonly IReadOnlyList<AppointmentFact> _appointments;
        private readonly IReadOnlyList<EncounterFact> _countedVisits;
        private readonly List<AppointmentFact> _counted;
        private readonly NextVisitGuideFacts? _guides;
        private readonly AppointmentFact? _lastCounted;
        private readonly EncounterFact? _lastVisit;
        private readonly bool _expectedToday;

        public Situation(DateOnly today, ExtractionSettings settings, IReadOnlyList<AppointmentFact> appointments, IReadOnlyList<EncounterFact> countedVisits, NextVisitGuideFacts? guides)
        {
            Today = today;
            Settings = settings;
            _appointments = appointments;
            _countedVisits = countedVisits;
            _guides = guides;
            _counted = appointments.Where(IsCountedAppointment).ToList();
            HasUpcoming = _counted.Any(a => a.StartDate > today);
            _expectedToday = IsExpectedToday(today, appointments);
            _lastCounted = _counted.Where(a => a.StartDate <= today).OrderByDescending(a => a.Start).ThenByDescending(a => a.Ref.Value, StringComparer.Ordinal).FirstOrDefault();
            _lastVisit = countedVisits.Where(e => e.StartDate <= today).OrderByDescending(e => e.Start).ThenByDescending(e => e.Ref.Value, StringComparer.Ordinal).FirstOrDefault();
            Standing = guides is null ? null : NextVisitRules.Evaluate(today, guides, appointments, countedVisits);
        }

        public DateOnly Today { get; }

        public ExtractionSettings Settings { get; }

        /// <summary>先の予定（今日より後の数える予定）があるか。診療科では絞らない（6.2節の限界）。</summary>
        public bool HasUpcoming { get; }

        /// <summary>いまの目安の見え方（C4 を使っていなければ null）。</summary>
        public NextVisitStanding? Standing { get; }

        /// <summary>当たった受診中断の条件の理由（C1・C2。6.3節）。1人が両方に当たれば2行。</summary>
        public List<Trigger> VisitTriggers()
        {
            var result = new List<Trigger>();
            if (HasUpcoming)
            {
                return result;
            }

            if (Settings.OverdueDays is { } overdue && LastCountedIsUnfulfilled)
            {
                var elapsed = Today.DayNumber - _lastCounted!.StartDate.DayNumber;
                if (elapsed >= overdue)
                {
                    result.Add(new Trigger(ConditionKind.AppointmentOverdue, ReferenceBasis.Appointment, _lastCounted.Ref, _lastCounted.StartDate, overdue, elapsed));
                }
            }

            // 今日来るはずの患者は拾わない（#1177）。C1・C4 と、拾った理由が残っているか（Remains）には、今日の予約を使わない。
            if (!_expectedToday && SinceLastVisitNow() is { } trigger)
            {
                result.Add(trigger);
            }

            return result;
        }

        /// <summary>C2 の日数はたっているのに、今日の予約があるので当たらないだけか。</summary>
        public bool IsHeldForToday => !HasUpcoming && _expectedToday && SinceLastVisitNow() is not null;

        private Trigger? SinceLastVisitNow() => Settings.SinceLastVisitDays is { } days ? SinceLastVisit(days) : null;

        private bool LastCountedIsUnfulfilled => _lastCounted is not null && !IsFulfilled(_lastCounted);

        private Trigger? SinceLastVisit(int days)
        {
            if (_lastVisit is null)
            {
                // 遡る期間の中に数える受診がない：少なくとも400日たったとみなし、すぐに拾う（設定の上限は365日なので必ず当たる）
                return new Trigger(ConditionKind.SinceLastVisit, ReferenceBasis.NoVisitInLookback, null, Today.AddDays(-LookbackDays), days, LookbackDays);
            }

            var elapsed = Today.DayNumber - _lastVisit.StartDate.DayNumber;
            return elapsed >= days ? new Trigger(ConditionKind.SinceLastVisit, ReferenceBasis.LastVisit, _lastVisit.Ref, _lastVisit.StartDate, days, elapsed) : null;
        }

        /// <summary>
        /// 作業の後の受診（作業を作った日以後の、数える受診）があるか。ただし、最後の受診より後の日付に、来院せずか、日が過ぎても予約済みのままの予定が
        /// 果たされずに残っていれば、また途切れているので「ない」（next-visit-follow-up.md 5.4節）。
        /// </summary>
        public bool VisitedSince(DateOnly createdOn) =>
            _lastVisit is { } visit && visit.StartDate >= createdOn
            && !_counted.Any(a => a.StartDate > visit.StartDate && !IsFulfilled(a)
                && ((a.State == AppointmentState.NoShow && a.StartDate <= Today) || (a.State is AppointmentState.Booked or AppointmentState.Pending && a.StartDate < Today)));

        /// <summary>
        /// 拾った理由が、いまの事実でもまだ残っているか（5.4節の表）。条件をいま使っているか・日数の設定を変えたかによらない（設定を変えただけでは消えない。HZ-218）。
        /// </summary>
        public bool Remains(VisitReason reason, DateOnly createdOn)
        {
            if (HasUpcoming)
            {
                return false;
            }

            switch (reason.Condition)
            {
                case ConditionKind.AppointmentOverdue:
                    // 日数は見ない：取り直した予約にまた来なかったとき、日数の数え直しで理由が消えて見えるため（5.7 の18・19）。
                    return !VisitedSince(createdOn) && (LastCountedIsUnfulfilled || AppointmentIsUnverifiable(reason));
                case ConditionKind.SinceLastVisit:
                    return SinceLastVisit(reason.ThresholdDays) is not null;
                case ConditionKind.NextVisitUnbooked when _guides is null:
                    return !VisitedSince(createdOn); // 目安を読んでいない（使っていない・設定が読めない）
                case ConditionKind.NextVisitUnbooked:
                    var guide = Standing!.Guide;
                    return guide is not null
                        ? IsPair(reason, guide.Ref.Value, guide.TargetDate!.Value)
                        : Standing.BaseDate is null && !_guides.Guides.Any(g => string.Equals(g.Ref.Value, reason.Reference, StringComparison.Ordinal));
                default:
                    throw new InvalidOperationException("受診中断の作業に、知らない条件の理由があります。");
            }
        }

        /// <summary>理由の予定がどうなったかを確かめられないか：応答のどこにもなく（遡る期間の外に出た）、その予定を果たす日付の受診もない。取り消し・誤登録で届いたものは「応答にある」。</summary>
        private bool AppointmentIsUnverifiable(VisitReason reason) =>
            !_appointments.Any(a => string.Equals(a.Ref.Value, reason.Reference, StringComparison.Ordinal))
            && !_countedVisits.Any(e => e.StartDate <= Today && e.StartDate >= reason.ReferenceDate.AddDays(-EarlyWindowDays));

        /// <summary>閉じたときの予約が、いまも取り消し・誤登録でなく見つかるか。</summary>
        public bool AppointmentStands(string? reference) =>
            _appointments.Concat(_guides?.AppointmentsFromBase ?? []).FirstOrDefault(a => string.Equals(a.Ref.Value, reference, StringComparison.Ordinal)) is { } booked && !IsLost(booked);

        /// <summary>
        /// 作業を作った後に最後の予定が変わり、それがいま取り消し・誤登録か（指紋の予定の部分だけを比べる。5.3 の6）。
        /// 指紋に予定の部分がなければ（この形で作っていない、取り込んだ行）比べられないので、変わったとみなす（拾う側に倒す）。
        /// </summary>
        public bool LastAppointmentWasLostSince(string createdFingerprint) =>
            LastAppointment(_appointments) is { } last && IsLost(last)
            && !createdFingerprint.EndsWith(AppointmentMark + AppointmentPart(last), StringComparison.Ordinal);

        private static bool IsLost(AppointmentFact appointment) => appointment.State is AppointmentState.Cancelled or AppointmentState.EnteredInError;

        private int EarlyWindowDays => Settings.EarlyWindowDays ?? 0;

        private bool IsFulfilled(AppointmentFact appointment) => ExtractionRules.IsFulfilled(appointment, _countedVisits, EarlyWindowDays);
    }

    /// <summary>
    /// 予定を果たした受診があるか（6.2節）。その予定を参照する数える受診があるか、予定の日から前倒しの許容を引いた日以後に始まった数える受診がある。
    /// 予定が fulfilled でも、果たした受診がなければ果たしていない（E2 の S21）。
    /// </summary>
    private static bool IsFulfilled(AppointmentFact appointment, IReadOnlyList<EncounterFact> countedVisits, int earlyWindowDays) =>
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
        var visitPart = lastVisit is null ? "-" : lastVisit.Ref.Value;
        return "v=" + visitPart + AppointmentMark + AppointmentPart(LastAppointment(appointments));
    }

    /// <summary>指紋の、予定の部分の始まり。参照（<see cref="SourceRef"/>）には | と = が入らないので、この印から後ろが予定の部分に決まる。</summary>
    private const string AppointmentMark = "|a=";

    private static AppointmentFact? LastAppointment(IReadOnlyList<AppointmentFact> appointments) =>
        appointments.OrderByDescending(a => a.Start).ThenByDescending(a => a.Ref.Value, StringComparer.Ordinal).FirstOrDefault();

    private static string AppointmentPart(AppointmentFact? appointment) => appointment is null ? "-" : $"{appointment.Ref.Value}:{appointment.State}";
}
