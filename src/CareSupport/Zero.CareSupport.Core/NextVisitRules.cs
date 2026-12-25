namespace Zero.CareSupport.Core;

/// <summary>次回の目安の状態（docs/specs/next-visit-follow-up.md 4.5節の読み替え）。</summary>
public enum NextVisitGuideState
{
    /// <summary>記録（目安の日がある）。</summary>
    Set,

    /// <summary>出さない（医師が次回を出さないとした。別の連携元の「済んだ」も）。</summary>
    Withdrawn,

    /// <summary>なかったもの（取り違え、取り消した受付）。判定には使わないが、「取り除かれたと確かめられた」ことの根拠になる（5.4節）。</summary>
    EnteredInError,
}

/// <summary>
/// 次回の目安の事務的な事実（4.2節、ADR-0064）。メモ・医師・記録した時刻・取り除きの理由は持たない。日付は日本時間の日付。
/// </summary>
/// <param name="Ref">目安の参照（業務上の識別子か「id:」付きの論理ID）。</param>
/// <param name="State">状態。</param>
/// <param name="BaseDate">基準の日（目安を記録した受診の日）。</param>
/// <param name="TargetDate">目安の日（<see cref="NextVisitGuideState.Set"/> のときだけ。必ずある）。</param>
public sealed record NextVisitGuideFact(SourceRef Ref, NextVisitGuideState State, DateOnly BaseDate, DateOnly? TargetDate);

/// <summary>読めた目安と、判定に使う予定。</summary>
/// <param name="Guides">1,200日前からの目安（取り除かれたものも含む）。</param>
/// <param name="AppointmentsFromBase">
/// 基にする目安の基準の日が、予定を遡る期間（<see cref="ExtractionRules.LookbackDays"/>）より前のときだけ、基準の日から読み直した予定。C4 の判定だけに使い、
/// C1・C2 と事実の指紋には使わない（4.5節）。読み直していなければ null。
/// </param>
public sealed record NextVisitGuideFacts(IReadOnlyList<NextVisitGuideFact> Guides, IReadOnlyList<AppointmentFact>? AppointmentsFromBase);

/// <summary>目安の後の予定の区分（5.1節の3）。</summary>
public enum NextVisitBooking
{
    /// <summary>数える予定も、取り消した予定もない（取らなかった）。</summary>
    NotBooked,

    /// <summary>数える予定はなく、取り消した予定がある。</summary>
    Cancelled,

    /// <summary>今日以後の、予約済み・未確定の予定がある。</summary>
    Booked,

    /// <summary>数える予定はあるが、来院せずか、日が過ぎても予約済み・未確定のままのものだけ。</summary>
    NoShowOnly,
}

/// <summary>いまの目安の見え方（5.1節。作業の詳細の nextVisitGuide と、抽出の判定が同じものを使う）。</summary>
/// <param name="Guide">基にする目安。ないとき・最後の受診の目安がすべて「出さない」のときは null。</param>
/// <param name="BaseDate">基準の日。目安が1つもなければ null。</param>
/// <param name="Booking">目安の後の予定の区分（<paramref name="Guide"/> があるときだけ）。</param>
/// <param name="ElapsedDays">目安の日から今日までの日数（先の日なら負。<paramref name="Guide"/> があるときだけ）。</param>
/// <param name="LatestVisitAfterBase">基準の日より後の、数える受診の最新の日。判定には使わない（7.3節）。</param>
public sealed record NextVisitStanding(NextVisitGuideFact? Guide, DateOnly? BaseDate, NextVisitBooking? Booking, int? ElapsedDays, DateOnly? LatestVisitAfterBase)
{
    /// <summary>目安の後に、予約がないか（取り消しただけも含む）。</summary>
    public bool Unbooked => Booking is NextVisitBooking.NotBooked or NextVisitBooking.Cancelled;
}

/// <summary>
/// 「次回の目安を過ぎたのに予約がない」（C4）の判定（docs/specs/next-visit-follow-up.md 5.1節）。
/// 規則の正本は docs/specs/next-visit-guide.md 6.7節（本体の一覧）で、変えるときは両方を同じ PR で直す（ADR-0064）。
/// 予定の数え方は C1・C2 の「数える予定」（<see cref="ExtractionRules.IsCountedAppointment"/>）と逆のところがある（来院・受診済みを数えない）ので、同じ関数を使わない。
/// </summary>
public static class NextVisitRules
{
    /// <summary>目安を遡って読む期間（基準の日から。4.5節）。目安の日は最大731日先、N は最大365日なので、どの目安も期間の外へ出る前に一度は当たる日が来る。</summary>
    public const int LookbackDays = 1200;

    /// <summary>
    /// 基にする目安（5.1節の1・2）：「なかったもの」を除き、基準の日が最も新しい日を見る。その日に「記録」があれば、目安の日の早いもの（同じなら参照の順）。
    /// その日がすべて「出さない」なら、目安はなし（前の日へ戻らない。基準の日だけを返す）。
    /// </summary>
    public static (NextVisitGuideFact? Guide, DateOnly? BaseDate) Choose(IReadOnlyList<NextVisitGuideFact> guides)
    {
        ArgumentNullException.ThrowIfNull(guides);
        var valid = guides.Where(g => g.State != NextVisitGuideState.EnteredInError).ToList();
        if (valid.Count == 0)
        {
            return (null, null);
        }

        var day = valid.Max(g => g.BaseDate);
        var chosen = valid.Where(g => g.BaseDate == day && g.State == NextVisitGuideState.Set)
            .OrderBy(g => g.TargetDate).ThenBy(g => g.Ref.Value, StringComparer.Ordinal).FirstOrDefault();
        return (chosen, day);
    }

    /// <summary>いまの目安と、その後の予定の見え方。</summary>
    /// <param name="today">今日（日本時間の日付）。</param>
    /// <param name="facts">読めた目安。</param>
    /// <param name="appointments">遡る期間の予定（基準の日から読み直していれば使わない）。</param>
    /// <param name="countedVisits">数える受診。</param>
    public static NextVisitStanding Evaluate(
        DateOnly today, NextVisitGuideFacts facts, IReadOnlyList<AppointmentFact> appointments, IReadOnlyList<EncounterFact> countedVisits)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(appointments);
        ArgumentNullException.ThrowIfNull(countedVisits);
        var (guide, baseDate) = Choose(facts.Guides);
        var latestVisit = baseDate is { } from ? countedVisits.Where(e => e.StartDate > from).Select(e => (DateOnly?)e.StartDate).Max() : null;
        if (guide is null)
        {
            return new NextVisitStanding(null, baseDate, null, null, latestVisit);
        }

        var after = (facts.AppointmentsFromBase ?? appointments).Where(a => a.StartDate > guide.BaseDate).ToList();
        var booking = after.Any(a => a.State is AppointmentState.Booked or AppointmentState.Pending && a.StartDate >= today) ? NextVisitBooking.Booked
            : after.Any(a => a.State is AppointmentState.Booked or AppointmentState.Pending or AppointmentState.NoShow) ? NextVisitBooking.NoShowOnly
            : after.Any(a => a.State == AppointmentState.Cancelled) ? NextVisitBooking.Cancelled
            : NextVisitBooking.NotBooked;
        return new NextVisitStanding(guide, baseDate, booking, today.DayNumber - guide.TargetDate!.Value.DayNumber, latestVisit);
    }

    /// <summary>目安の後に予約がなく、目安の日から N 日以上たっていれば、C4 の理由（5.1節の3・4）。</summary>
    public static Trigger? TriggerOf(NextVisitStanding standing, int overdueDays)
    {
        ArgumentNullException.ThrowIfNull(standing);
        return standing is { Guide: { TargetDate: { } target } guide, Unbooked: true, ElapsedDays: { } elapsed } && elapsed >= overdueDays
            ? new Trigger(ConditionKind.NextVisitUnbooked, ReferenceBasis.NextVisitGuide, guide.Ref, target, overdueDays, elapsed)
            : null;
    }
}
