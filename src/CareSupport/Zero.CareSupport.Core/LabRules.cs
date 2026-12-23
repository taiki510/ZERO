namespace Zero.CareSupport.Core;

/// <summary>検査の指示の状態（docs/specs/missed-lab-follow-up.md 4.4）。active だけが生きている。取り消し・完了・誤登録などは「指示が終わった」。</summary>
public enum LabOrderState
{
    Active,
    Ended,
}

/// <summary>
/// 検査の指示の事務的な事実（4.4・ADR-0060）。検査の名前・コード・検体・検査会社・依頼医・緊急の印は持たない（受入条件 LM-4 が項目の数と名前を固定する）。
/// 日付は日本時間の日付。
/// </summary>
/// <param name="Ref">指示の参照（業務上の識別子か「id:」付きの論理ID。形は <see cref="SourceRef"/> と同じで、連携元の口が確かめてから渡す）。</param>
/// <param name="State">状態。</param>
/// <param name="FinalizedOn">指示を確定した日。</param>
/// <param name="EncounterSourceId">指示を出した受診の、連携元の論理ID（ないことがある）。</param>
/// <param name="OccurrenceDate">検査の日。null は「次回の受診時」（日付がない）。</param>
public sealed record LabOrderFact(string Ref, LabOrderState State, DateOnly FinalizedOn, string? EncounterSourceId, DateOnly? OccurrenceDate);

/// <summary>検査の結果の報告の事務的な事実（4.4・ADR-0060）。結果のある状態の報告だけを渡す。値・項目・検査会社・受付番号は持たない。</summary>
/// <param name="OrderRef">結び付いている指示の参照（<see cref="LabOrderFact.Ref"/> と同じ形）。指示を選ばずに患者だけへ結び付けた報告は null。</param>
/// <param name="CollectedOn">採取した日。</param>
public sealed record LabReportFact(string? OrderRef, DateOnly CollectedOn);

/// <summary>いまの指示の見え方（7.2 の labOrders[].state）。</summary>
public enum LabOrderStanding
{
    NoResult,
    ResultLinked,
    OrderEnded,

    /// <summary>読めた指示の中にない、または遡る期間の外に出た。確かめられないことを「済んだ」と言わない（5.4）。</summary>
    Unknown,
}

/// <summary>読めた指示1件の、今日の見え方。</summary>
/// <param name="Order">指示の事実。</param>
/// <param name="Standing">見え方。</param>
/// <param name="BasisDate">基準の日（2.2）。「次回の受診時」の指示で、まだ次の受診がなければ null。</param>
/// <param name="Matches">いま条件に当たるか（5.1 の2〜4）。</param>
/// <param name="LinkedCollectedOn">結び付いた結果のうち最新の採取日。</param>
public sealed record LabOrderStatus(LabOrderFact Order, LabOrderStanding Standing, DateOnly? BasisDate, bool Matches, DateOnly? LinkedCollectedOn);

/// <summary>患者のいま有効な登録の、対応済みで閉じた検査漏れの作業（5.3）。</summary>
/// <param name="TaskId">作業。</param>
/// <param name="ClosedAt">閉じた日時。</param>
/// <param name="ClosedOn">閉じた日（日本時間）。</param>
/// <param name="Outcome">閉じ方。</param>
/// <param name="AppointmentRef">「対応済み（予約あり）」のときの予約。</param>
/// <param name="RetractedAfterClose">閉じた後に、連絡の試みへ誤記の印が付いたか。</param>
/// <param name="OrderRefs">作業の理由の指示。</param>
public sealed record ClosedLabTask(
    Guid TaskId, DateTimeOffset ClosedAt, DateOnly ClosedOn, TaskOutcome Outcome, string? AppointmentRef, bool RetractedAfterClose, IReadOnlyList<string> OrderRefs);

/// <summary>検査漏れの開いた作業の印（5.4）。</summary>
/// <param name="State">last_match_state。</param>
/// <param name="ReasonsResolved">理由の指示がすべて読めて、どれも結果があるか終わっていると確かめたか。</param>
public sealed record LabTaskMarks(MatchState State, bool ReasonsResolved);

/// <summary>1人の患者についての検査漏れの判定の結果（5.2）。</summary>
/// <param name="Outcome">結果。</param>
/// <param name="Triggers">作業を作るときの理由（片付いていない指示ごとに1行。基準の日の古い順、同じなら参照の順）。</param>
/// <param name="StillMatchingTaskId">「閉じた後も条件に当たり続けている」に出す、片付けている作業（Suppressed のときだけ）。</param>
/// <param name="Uncovered">いま当たるが、開いた作業の理由になく、片付いてもいない指示（開いた作業があるときだけ）。</param>
/// <param name="Marks">開いた作業の印（開いた作業があるときだけ）。</param>
public sealed record LabDecision(DecisionOutcome Outcome, IReadOnlyList<Trigger> Triggers, Guid? StillMatchingTaskId, IReadOnlyList<LabOrderStatus> Uncovered, LabTaskMarks? Marks);

/// <summary>
/// 検査漏れの抽出の判定（docs/specs/missed-lab-follow-up.md 5節、REQ-812）。指示と結果の有無・日付だけで判定する。検査の名前・値・病名・年齢・性別は使わない（F-23、ADR-0060）。
/// 受診中断の判定（<see cref="ExtractionRules"/>）とは分け、互いの作業の印・件数に触らない。今日の日付（日本時間）は引数で受け取る。
/// </summary>
public static class LabRules
{
    /// <summary>日数の設定の上限（5.1）。400日の遡る期間の中で、「次回の受診時」の指示が少なくとも一度は拾われる長さを残す。</summary>
    public const int MaxDays = 180;

    private static readonly HashSet<AppointmentState> LostAppointmentStates = [AppointmentState.Cancelled, AppointmentState.NoShow, AppointmentState.EnteredInError];

    /// <summary>読めた指示の見え方を、参照の順で決める（2.2・5.1）。</summary>
    public static IReadOnlyList<LabOrderStatus> Evaluate(
        DateOnly today, int overdueDays, IReadOnlySet<string> visitClasses, IReadOnlyList<LabOrderFact> orders, IReadOnlyList<LabReportFact> reports, IReadOnlyList<EncounterFact> encounters)
    {
        ArgumentNullException.ThrowIfNull(visitClasses);
        ArgumentNullException.ThrowIfNull(orders);
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(encounters);
        var since = today.AddDays(-ExtractionRules.LookbackDays);
        var collected = reports.Where(r => r.OrderRef is not null).GroupBy(r => r.OrderRef!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Max(r => r.CollectedOn), StringComparer.Ordinal);
        return orders.OrderBy(o => o.Ref, StringComparer.Ordinal).Select(order =>
        {
            DateOnly? linked = collected.TryGetValue(order.Ref, out var on) ? on : null;
            var basis = BasisDate(order, encounters, visitClasses);
            var inLookback = (order.OccurrenceDate ?? order.FinalizedOn) >= since;
            var standing = !inLookback ? LabOrderStanding.Unknown
                : linked is not null ? LabOrderStanding.ResultLinked
                : order.State != LabOrderState.Active ? LabOrderStanding.OrderEnded
                : LabOrderStanding.NoResult;
            var matches = standing == LabOrderStanding.NoResult && basis is { } day && today.DayNumber - day.DayNumber >= overdueDays;
            return new LabOrderStatus(order, standing, basis, matches, linked);
        }).ToList();
    }

    /// <summary>
    /// 基準の日（2.2）。日付のある指示はその日。日付のない指示（次回の受診時）は、指示を出した受診の日（読めなければ確定した日）より後の、最初の数える受診の日。
    /// 同じ日の2つ目の受付は「次回」にしない。
    /// </summary>
    private static DateOnly? BasisDate(LabOrderFact order, IReadOnlyList<EncounterFact> encounters, IReadOnlySet<string> visitClasses)
    {
        if (order.OccurrenceDate is { } date)
        {
            return date;
        }

        var orderedIn = order.EncounterSourceId is { } id ? encounters.FirstOrDefault(e => string.Equals(e.SourceId, id, StringComparison.Ordinal)) : null;
        var from = orderedIn?.StartDate ?? order.FinalizedOn;
        return encounters.Where(e => e.StartDate > from && ExtractionRules.IsCountedEncounter(e, visitClasses)).Select(e => (DateOnly?)e.StartDate).Min();
    }

    /// <summary>
    /// 1人の患者を判定する（5.2）。
    /// </summary>
    /// <param name="today">今日（日本時間の日付）。</param>
    /// <param name="settings">有効な設定（C3 を使っているときだけ呼ぶ）。</param>
    /// <param name="patient">患者の事実。</param>
    /// <param name="orders">読めた指示の見え方（<see cref="Evaluate"/>）。</param>
    /// <param name="appointments">予定（予約で閉じた作業の予約が生きているかを見る）。</param>
    /// <param name="openReasons">患者の開いた検査漏れの作業の理由の指示。開いた作業がなければ null。</param>
    /// <param name="closed">患者のいま有効な登録の、対応済みの検査漏れの作業（前の登録のものを渡さない）。</param>
    public static LabDecision Decide(
        DateOnly today, ExtractionSettings settings, PatientFacts patient, IReadOnlyList<LabOrderStatus> orders, IReadOnlyList<AppointmentFact> appointments,
        IReadOnlyList<string>? openReasons, IReadOnlyList<ClosedLabTask> closed)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(patient);
        ArgumentNullException.ThrowIfNull(orders);
        var overdue = settings.LabOverdueDays ?? throw new ArgumentException("検査漏れの条件を使っていません。", nameof(settings));
        if (!patient.Active || patient.Deceased)
        {
            return new LabDecision(DecisionOutcome.OutOfScope, [], null, [], openReasons is null ? null : new LabTaskMarks(MatchState.OutOfScope, false));
        }

        var matching = orders.Where(o => o.Matches).OrderBy(o => o.BasisDate).ThenBy(o => o.Order.Ref, StringComparer.Ordinal).ToList();
        var settling = closed.Where(t => Settles(today, settings, overdue, t, appointments)).ToList();
        if (openReasons is not null)
        {
            var uncovered = matching.Where(o => !openReasons.Contains(o.Order.Ref, StringComparer.Ordinal) && !IsSettled(o, settling)).ToList();
            return new LabDecision(matching.Count == 0 ? DecisionOutcome.NotMatching : DecisionOutcome.AlreadyOpen, [], null, uncovered, MarksOf(openReasons, orders));
        }

        if (matching.Count == 0)
        {
            return new LabDecision(DecisionOutcome.NotMatching, [], null, [], null);
        }

        var remaining = matching.Where(o => !IsSettled(o, settling)).ToList();
        if (remaining.Count > 0)
        {
            var triggers = remaining.Select(o => new Trigger(
                ConditionKind.LabOrderWithoutResult, ReferenceBasis.LabOrder, SourceRef.FromStored(o.Order.Ref), o.BasisDate!.Value, overdue, today.DayNumber - o.BasisDate.Value.DayNumber)).ToList();
            return new LabDecision(DecisionOutcome.Create, triggers, null, [], null);
        }

        var still = settling.Where(t => matching.Any(o => t.OrderRefs.Contains(o.Order.Ref, StringComparer.Ordinal))).OrderByDescending(t => t.ClosedAt).ThenByDescending(t => t.TaskId).First();
        return new LabDecision(DecisionOutcome.Suppressed, [], still.TaskId, [], null);
    }

    /// <summary>開いた作業の印（5.4）。その作業の理由の指示だけを見る。</summary>
    public static LabTaskMarks MarksOf(IReadOnlyList<string> reasons, IReadOnlyList<LabOrderStatus> orders)
    {
        ArgumentNullException.ThrowIfNull(reasons);
        var statuses = reasons.Select(r => orders.FirstOrDefault(o => string.Equals(o.Order.Ref, r, StringComparison.Ordinal))).ToList();
        if (statuses.Count == 0 || statuses.Any(s => s is null || s.Standing == LabOrderStanding.Unknown || s.Matches))
        {
            return new LabTaskMarks(MatchState.Matching, false);
        }

        return new LabTaskMarks(MatchState.NoLongerMatching, statuses.All(s => s!.Standing is LabOrderStanding.ResultLinked or LabOrderStanding.OrderEnded));
    }

    /// <summary>この作業が、理由の指示をいまも片付けているか（5.3 の1〜5。取消は渡さない）。</summary>
    private static bool Settles(DateOnly today, ExtractionSettings settings, int overdue, ClosedLabTask task, IReadOnlyList<AppointmentFact> appointments)
    {
        if (task.RetractedAfterClose || task.Outcome == TaskOutcome.LabResolved)
        {
            return false;
        }

        if (task.Outcome == TaskOutcome.AppointmentBooked)
        {
            var booked = appointments.FirstOrDefault(a => string.Equals(a.Ref.Value, task.AppointmentRef, StringComparison.Ordinal));
            if (booked is null || LostAppointmentStates.Contains(booked.State) || today >= booked.StartDate.AddDays(overdue))
            {
                return false;
            }
        }

        return settings.RepickAfterCloseDays is not { } days || today.DayNumber - task.ClosedOn.DayNumber < days;
    }

    private static bool IsSettled(LabOrderStatus order, List<ClosedLabTask> settling) => settling.Any(t => t.OrderRefs.Contains(order.Order.Ref, StringComparer.Ordinal));

    /// <summary>この指示を、いまも片付けている作業があるか（詳細の coverage。5.3）。</summary>
    public static bool IsSettled(
        DateOnly today, ExtractionSettings settings, LabOrderStatus order, IReadOnlyList<ClosedLabTask> closed, IReadOnlyList<AppointmentFact> appointments)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(order);
        return settings.LabOverdueDays is { } overdue && IsSettled(order, closed.Where(t => Settles(today, settings, overdue, t, appointments)).ToList());
    }
}
