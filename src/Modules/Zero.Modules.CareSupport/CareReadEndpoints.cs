using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Zero.CareSupport.Core;
using Zero.CareSupport.Fhir;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;

namespace Zero.Modules.CareSupport;

/// <summary>
/// 継続管理の読みの API と抽出の API（docs/specs/care-followup.md 8.1節と 8.2節の POST /extraction-runs）。
/// 連携元の患者の表示（氏名・電話番号）は毎回連携元から読み、保存しない。連携元で読めないときは患者番号だけを出し、氏名を出さない（5.3節）。
/// </summary>
internal static class CareReadEndpoints
{
    private static readonly string Open = CareCodes.Code(CareTaskStatus.Open);
    private static readonly string Active = CareCodes.Code(EnrollmentStatus.Active);

    // ---- 条件（GET /conditions） ----

    /// <summary>条件の利用者向けの文と、いつも出す限界の文（8.1節。HZ-202・CASE-02-S5・F-23）。</summary>
    internal static (object[] Conditions, List<string> Limitations) DescribeConditions(ExtractionSettings settings, IReadOnlyDictionary<string, CareSettingSource> sources)
    {
        static string SourceName(CareSettingSource source) => source switch
        {
            CareSettingSource.Stored => "stored",
            CareSettingSource.Default => "default",
            _ => "failsafe",
        };

        var c1Source = sources.GetValueOrDefault(CareSettingKeys.OverdueDays, CareSettingSource.Default);
        var c2Source = sources.GetValueOrDefault(CareSettingKeys.SinceLastVisitDays, CareSettingSource.Default);
        var c3Source = sources.GetValueOrDefault(CareSettingKeys.LabOverdueDays, CareSettingSource.Default);
        var c4Source = sources.GetValueOrDefault(CareSettingKeys.NextVisitOverdueDays, CareSettingSource.Default);
        const string Unreadable = "設定が読めないため、いまは使っていない";
        var conditions = new object[]
        {
            new
            {
                kind = CareCodes.Code(ConditionKind.AppointmentOverdue),
                name = "予定の超過",
                inUse = settings.OverdueDays is not null,
                days = settings.OverdueDays,
                source = SourceName(c1Source),
                text = settings.OverdueDays is { } d1 ? $"最後の予定の日から{d1}日以上たっても受診がなく、先の予定がない"
                    : c1Source == CareSettingSource.FailSafe ? Unreadable : "使っていない",
            },
            new
            {
                kind = CareCodes.Code(ConditionKind.SinceLastVisit),
                name = "最終受診からの期間",
                inUse = settings.SinceLastVisitDays is not null,
                days = settings.SinceLastVisitDays,
                source = SourceName(c2Source),
                text = settings.SinceLastVisitDays is { } d2 ? $"最後の受診から{d2}日以上たち、先の予定がない（{ExtractionRules.LookbackDays}日以内に受診がなければ、すぐに拾う。今日来る予約があれば拾わない）"
                    : c2Source == CareSettingSource.FailSafe ? Unreadable : "使っていない",
            },
            new
            {
                kind = CareCodes.Code(ConditionKind.LabOrderWithoutResult),
                name = "検査の結果なし",
                inUse = settings.LabOverdueDays is not null,
                days = settings.LabOverdueDays,
                source = SourceName(c3Source),
                text = settings.LabOverdueDays is { } d3 ? $"検査の日から{d3}日以上たっても、指示に結び付いた結果がない"
                    : c3Source == CareSettingSource.FailSafe ? Unreadable : "使っていない",
            },
            new
            {
                kind = CareCodes.Code(ConditionKind.NextVisitUnbooked),
                name = "次回の目安",
                inUse = settings.NextVisitOverdueDays is not null,
                days = settings.NextVisitOverdueDays,
                source = SourceName(c4Source),
                text = settings.NextVisitOverdueDays is { } d4 ? $"医師が記録した次回の目安の日から{d4}日以上たっても、目安の後の予約がない"
                    : c4Source == CareSettingSource.FailSafe ? Unreadable : "使っていない",
            },
        };

        var limitations = new List<string>
        {
            "診療科で絞っていないので、予定の日に来院せず、その後に別の用件で受診した患者は拾えない",
            "診療科で絞っていないので、別の用件・別の診療科の先の予約がある患者は拾えない",
        };
        if (settings.SinceLastVisitDays is null)
        {
            limitations.Add(settings.NextVisitOverdueDays is null
                ? "最終受診からの期間の条件を使っていないので、予定を取り消して取り直していない患者・次の予定がない患者は拾えない"
                : "最終受診からの期間の条件を使っていないので、予定を取り消して取り直していない患者・次の予定がない患者は、次回の目安があるときだけ拾う");
        }

        // 次回の目安（next-visit-follow-up.md 7.2）。拾えないもの・拾いすぎるもの・本体の一覧との関係を出す（HZ-202）。
        if (settings.NextVisitOverdueDays is not null)
        {
            limitations.AddRange(
            [
                "次回の目安を記録していない受診の後と、医師が「次回を出さない」とした患者は、次回の目安の条件では拾わない",
                "予約はあるが来院しなかった患者は、次回の目安の条件では拾わない。「予定の超過」の条件で拾う" + (settings.OverdueDays is null ? "が、いまは使っていないので拾えない" : ""),
                "目安を記録した受診の後の日に予約が1つでもある患者は、別の用件の予約や、目安から大きく離れた予約でも、次回の目安の条件では拾わない",
                $"次回の目安を記録した最後の受診から{NextVisitRules.LookbackDays}日を過ぎた患者は、次回の目安の条件では拾わない",
                "台帳に登録していない患者の次回の目安は拾わない（本体の「次回の目安・予約なし」の一覧で見る）",
                "次回の目安の後に受診していても、新しい目安も先の予約もない患者は拾う。来たばかりのことがあるので、連絡の前に最後の受診を確かめてください",
                "本体の「次回の目安・予約なし」の一覧（目安はあるが予約がない患者。医師・看護師・医事職員が見られる）にも同じ患者が出る。連絡の前に、予約が取られていないかを確かめてください",
            ]);
        }

        // 検査の結果なし（missed-lab-follow-up.md 7.1）。どの漏れが拾えないかを、使っている日数から計算した値で出す（HZ-227）。
        if (settings.LabOverdueDays is { } labDays)
        {
            limitations.AddRange(
            [
                "台帳に登録していない患者の検査の指示は拾わない",
                "院内で行う検査の指示は拾わない（結果を記録する道がないため）",
                $"「次回の受診時」の検査の指示は、次の受診があるまで拾わない。指示から次の受診まで{ExtractionRules.LookbackDays - labDays}日より長くあくと、一度も拾わない",
                "指示した検査の一部の結果だけが届いていても「結果あり」とするので、残りの検査の漏れは拾えない",
                "患者や指示に結び付いていない結果は「結果なし」と数える。検査が済んでいて、結果が「照合できなかった結果」の一覧に残っていることがある",
                $"検査の日（「次回の受診時」の指示は、確定した日）から{ExtractionRules.LookbackDays}日を過ぎた指示は拾わない",
                "指示の日や予定の日より前に採った検体の結果でも、指示に結び付いていれば「結果あり」とする",
            ]);
        }
        else
        {
            limitations.Add("検査の結果なしの条件を使っていないので、検査の結果がない指示は拾っていない");
        }

        var failsafe = new List<string>();
        if (c1Source == CareSettingSource.FailSafe)
        {
            failsafe.Add("予定の超過");
        }

        if (c2Source == CareSettingSource.FailSafe)
        {
            failsafe.Add("最終受診からの期間");
        }

        if (c3Source == CareSettingSource.FailSafe)
        {
            failsafe.Add("検査の結果なし");
        }

        if (c4Source == CareSettingSource.FailSafe)
        {
            failsafe.Add("次回の目安");
        }

        if (settings.NoConditionInUse)
        {
            limitations.Add(failsafe.Count > 0 ? "設定が読めないため、いまは何も拾っていない" : "条件が設定されていないので、何も拾わない");
        }

        foreach (var name in failsafe)
        {
            limitations.Add($"設定が読めないため、「{name}」で拾っていない。設定を確かめてください");
        }

        if (sources.GetValueOrDefault(CareSettingKeys.VisitClasses) == CareSettingSource.FailSafe)
        {
            limitations.Add("受診に数える区分の設定が読めないため、外来（AMB）だけを数えている。設定を確かめてください");
        }

        return (conditions, limitations);
    }

    public static async Task<IResult> ConditionsAsync(CareDb care, CareSourceResolver sources, CareSettingStore settingsStore, CancellationToken ct)
    {
        await care.UnitOfWork.BeginAsync(ct);
        var source = await sources.CurrentAsync(ct);
        var (settings, settingSources) = await settingsStore.ReadExtractionSettingsAsync(ct);
        var lastRun = await care.Db.ExtractionRuns.AsNoTracking().OrderByDescending(r => r.RunAt).FirstOrDefaultAsync(ct);
        var needsCheck = await care.Db.Enrollments.AsNoTracking().CountAsync(e => e.Status == Active && e.LastSourceState != null && e.LastSourceState != "readable", ct);
        await care.UnitOfWork.RollbackAsync(ct);
        var (conditions, limitations) = DescribeConditions(settings, settingSources);
        if (source?.Configuration.Kind == CareSourceConfigurations.ZeroKind)
        {
            // 本体には死亡の記録がまだないので、連携元が本体のときは「連携元で死亡」が起きない（fhir-read-api.md 5.3節、15節の順2）。
            limitations.Add("連携元（本体）には死亡の記録がないため、亡くなった患者も台帳を終えるまで拾われる。亡くなったと分かったら台帳を終えてください");
        }

        return Results.Ok(new
        {
            sourceConfigured = source is not null,

            // 連携元の種類（zero・fixture）。画面は、本体のときだけ［本体で患者を開く］を出す（12.11 の1）。
            sourceKind = source?.Configuration.Kind,

            // 患者の鍵の system。画面は、開いている患者の番号と組にして送る（care-enrollment.md 6.3。画面に写しの定数を持たない）。
            patientIdentifierSystem = source?.Configuration.PatientIdentifierSystem,
            conditions,
            earlyWindowDays = settings.EarlyWindowDays,
            repickAfterCloseDays = settings.RepickAfterCloseDays,
            visitClasses = settings.VisitClasses.Order(StringComparer.Ordinal).ToArray(),
            limitations,
            lastRun = lastRun is null ? null : RunBody(lastRun, null),
            enrollmentsToCheckCount = needsCheck,
        });
    }

    internal static object RunBody(ExtractionRunRow run, string? notice) => new
    {
        runId = run.Id,
        runAt = run.RunAt,
        asOfDate = CareInput.Iso(run.AsOfDate),
        outcome = run.Outcome,
        overdueDays = run.OverdueDays,
        sinceLastVisitDays = run.SinceLastVisitDays,
        earlyWindowDays = run.EarlyWindowDays,
        repickAfterCloseDays = run.RepickAfterCloseDays,
        failsafeSettingKeys = run.FailsafeSettingKeys,
        visitClasses = run.VisitClasses,
        enrolledCount = run.EnrolledCount,
        createdCount = run.CreatedCount,
        alreadyOpenCount = run.AlreadyOpenCount,
        suppressedCount = run.SuppressedCount,
        unreadableCount = run.UnreadableCount,
        outOfScopeCount = run.OutOfScopeCount,
        notMatchingCount = run.NotMatchingCount,
        labOverdueDays = run.LabOverdueDays,
        labCreatedCount = run.LabCreatedCount,
        labAlreadyOpenCount = run.LabAlreadyOpenCount,
        labSuppressedCount = run.LabSuppressedCount,
        labNotMatchingCount = run.LabNotMatchingCount,
        nextVisitOverdueDays = run.NextVisitOverdueDays,
        notice,
    };

    // ---- 抽出（POST /extraction-runs、GET /extraction-runs/latest） ----

    public static async Task<IResult> ExtractAsync(ExtractionService service, CancellationToken ct) =>
        await service.RunAsync(ct) switch
        {
            ExtractionResult.NotConfigured => CareInput.NotConfigured(),
            ExtractionResult.SourceFailed => CareInput.SourceUnavailable(),
            ExtractionResult.InProgress => CareInput.Problem(StatusCodes.Status409Conflict, "extraction-in-progress", "ほかの職員の抽出が動いています。終わってから一覧を開き直してください"),
            ExtractionResult.Completed completed => Results.Ok(RunBody(completed.Run, completed.Notice)),
            _ => throw new InvalidOperationException(),
        };

    public static async Task<IResult> LatestRunAsync(CareDb care, CancellationToken ct)
    {
        await care.UnitOfWork.BeginAsync(ct);
        var lastRun = await care.Db.ExtractionRuns.AsNoTracking().OrderByDescending(r => r.RunAt).FirstOrDefaultAsync(ct);
        await care.UnitOfWork.RollbackAsync(ct);
        return lastRun is null ? CareInput.NotFound() : Results.Ok(RunBody(lastRun, null));
    }

    // ---- 一覧（GET /tasks） ----

    private sealed record PatientView(object Patient, string? LastVisitDate, object? LastAppointment, string? Phone, IReadOnlyList<AppointmentFact> Appointments)
    {
        /// <summary>読めなかった理由（読めたら null）。</summary>
        public string? UnreadableReason { get; init; }

        /// <summary>読めた患者（状態は「読める」・使われていない・死亡のどれか）と、その受診。検査の読み（missed-lab-follow-up.md 7.2）に使う。</summary>
        public SourcePatientLookup? Lookup { get; init; }

        public IReadOnlyList<EncounterFact> Encounters { get; init; } = [];
    }

    /// <summary>
    /// 読めなかった理由（12.11 の8 の unreadableReason）。画面は readable=false のとき、予定・受診・電話番号の値を「ない」と読まず「分かりません」と出す。
    /// </summary>
    private static string UnreadableReason(SourceState state) => state switch
    {
        SourceState.NotFound => "not-found",
        SourceState.Ambiguous => "ambiguous",
        SourceState.Malformed => "malformed",
        SourceState.KeySystemMismatch => "key-system-mismatch",
        SourceState.IdentityMismatch => "identity-mismatch",
        SourceState.IdentityUnconfirmed => "identity-unconfirmed",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "読める状態に読めなかった理由はありません"),
    };

    /// <summary>
    /// 連携元の患者の表示を読む。読めなければ患者番号と読めなかった理由だけ（氏名を出さない。5.3節）。
    /// 患者をちょうど1人読めたら、登録のときに確かめた生年月日（<paramref name="identityBirthDate"/>）と照らし（6.7節の本人の照らし）、
    /// 合わなければ読めないとして、氏名・カナ・生年月日・電話番号・予定・受診を返さない（別の人の情報を出さない。予定・受診はそもそも読まない）。
    /// </summary>
    private static async Task<PatientView> ReadPatientAsync(
        CareSource? source, SourcePatientKey key, DateOnly? identityBirthDate, IReadOnlySet<string> visitClasses, DateOnly today, CancellationToken ct)
    {
        PatientView Fallback(string reason) => new(
            new { patientKey = new { system = key.System, value = key.Value }, readable = false, unreadableReason = reason, name = (string?)null }, null, null, null, []) { UnreadableReason = reason };
        if (source is null)
        {
            return Fallback("source-not-configured");
        }

        if (!string.Equals(source.Configuration.PatientIdentifierSystem, key.System, StringComparison.Ordinal))
        {
            return Fallback(UnreadableReason(SourceState.KeySystemMismatch));
        }

        try
        {
            var lookup = await source.Source.FindPatientAsync(key, ct);
            if (lookup.Patient is not { } patient)
            {
                return Fallback(UnreadableReason(lookup.State));
            }

            var identity = IdentityRules.Check(lookup.State, identityBirthDate, patient.Display.BirthDate);
            if (IdentityRules.IsIdentityFailure(identity))
            {
                return Fallback(UnreadableReason(identity));
            }

            var since = today.AddDays(-ExtractionRules.LookbackDays);
            var appointments = await source.Source.ReadAppointmentsAsync(patient.Handle, since, ct);
            var encounters = await source.Source.ReadEncountersAsync(patient.Handle, since, ct);
            var lastVisit = encounters.Where(e => ExtractionRules.IsCountedEncounter(e, visitClasses)).OrderByDescending(e => e.Start).FirstOrDefault();
            var lastAppointment = appointments.OrderByDescending(a => a.Start).FirstOrDefault();
            var display = patient.Display;
            return new PatientView(
                new
                {
                    patientKey = new { system = key.System, value = key.Value },
                    readable = true,
                    unreadableReason = (string?)null,
                    name = display.Name,
                    kana = display.Kana,
                    birthDate = display.BirthDate is { } birth ? CareInput.Iso(birth) : null,
                    age = display.BirthDate is { } born ? CareDb.Age(born, today) : (int?)null,
                    gender = display.Gender,
                    sourceState = CareCodes.Code(lookup.State),
                },
                lastVisit is null ? null : CareInput.Iso(lastVisit.StartDate),
                lastAppointment is null
                    ? null
                    : new
                    {
                        appointmentRef = lastAppointment.Ref.Value,
                        date = CareInput.Iso(lastAppointment.StartDate),
                        start = CareDb.JapanIso(lastAppointment.Start),
                        status = lastAppointment.State.FhirCode(),
                        // 予定が fulfilled でも、果たした受診がなければ食い違いとして印を出す（6.2節。E2 の S21）
                        fulfilledWithoutVisit = lastAppointment.State == AppointmentState.Fulfilled
                            && !encounters.Any(e => ExtractionRules.IsCountedEncounter(e, visitClasses) && (e.AppointmentSourceIds.Contains(lastAppointment.SourceId) || e.StartDate >= lastAppointment.StartDate)),
                    },
                display.Phone,
                appointments) { Lookup = lookup, Encounters = encounters };
        }
        catch (ClinicalSourceReadException)
        {
            return Fallback("source-unavailable");
        }
    }

    /// <summary>職員が読む文の中の日付（YYYY/MM/DD。画面のほかの日付と形をそろえる）。</summary>
    private static string Slash(DateOnly date) => date.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);

    private static object TriggerBody(TaskTriggerRow t) => new
    {
        condition = t.ConditionKind,
        basis = t.ReferenceBasis,
        referenceRef = t.ReferenceRef,
        referenceDate = CareInput.Iso(t.ReferenceDate),
        thresholdDays = t.ThresholdDays,
        elapsedDays = t.ElapsedDays,
        asOfDate = CareInput.Iso(t.AsOfDate),
        text = t.ReferenceBasis switch
        {
            "no_visit_in_lookback" => $"{ExtractionRules.LookbackDays}日以内に受診なし（{t.ThresholdDays}日以上の条件）",
            "last_visit" => $"最後の受診（{Slash(t.ReferenceDate)}）から{t.ElapsedDays}日（{t.ThresholdDays}日以上の条件）",
            "appointment" => $"予定の日（{Slash(t.ReferenceDate)}）から{t.ElapsedDays}日たって受診なし（{t.ThresholdDays}日以上の条件）",
            "lab_order" => $"検査の日（{Slash(t.ReferenceDate)}）から{t.ElapsedDays}日たって、結び付いた結果がない（{t.ThresholdDays}日以上の条件）",
            "next_visit_guide" => $"次回の目安の日（{Slash(t.ReferenceDate)}）から{t.ElapsedDays}日たって、目安の後の予約がない（{t.ThresholdDays}日以上の条件）",
            _ => throw new InvalidOperationException("知らない理由の基準です（別の種類の文で見せない）。"),
        },
    };

    private static bool IsLab(TaskRow task) => CareCodes.Parse<CareTaskKind>(task.Kind) == CareTaskKind.MissedLabFollowUp;

    private static bool HasGuideReason(IEnumerable<TaskTriggerRow> triggers) => triggers.Any(t => t.ConditionKind == CareCodes.Code(ConditionKind.NextVisitUnbooked));

    /// <summary>
    /// 「受診を確かめた」で閉じられるか（next-visit-follow-up.md 5.5節の表）。閉じる操作と、一覧・詳細の visitConfirmable がこの1つを使う。画面は規則を組み直さない。
    /// 閉じた作業は、もう閉じられないので偽。
    /// </summary>
    internal static bool VisitConfirmable(TaskRow task, bool hasGuideReason) => task.Status == Open && ExtractionRules.VisitConfirmable(
        CareCodes.Parse<CareTaskKind>(task.Kind), hasGuideReason, task.LastMatchState is { } state ? CareCodes.Parse<MatchState>(state) : null, task.VisitOrBookingFound);

    /// <summary>
    /// 抽出の後の印の文（care-followup.md 6.6、missed-lab-follow-up.md 7.2・12.3・12.8 の2、next-visit-follow-up.md 7.3）。種類で分ける。
    /// 受診中断では、受診も先の予約も確かめていないのに「先の予定か受診がある」と言わない（HZ-219）。
    /// </summary>
    /// <param name="onlyReasonRemains">いまの条件には当たらず、拾った理由が残っているか、今日の予約があるので当たらないだけか（<see cref="OnlyReasonRemains"/>）。</param>
    /// <param name="expectedToday">今日来るはずの予約があるか（<see cref="ExtractionRules.IsExpectedToday"/>）。その日に来る患者を「先の予約がない」と読んで連絡しないように、文を分ける（#1177、HZ-218）。</param>
    private static string? MatchStateText(TaskRow task, bool hasGuideReason, bool onlyReasonRemains, bool expectedToday, bool labInUse)
    {
        if (!IsLab(task))
        {
            return task.LastMatchState switch
            {
                "no_longer_matching" when task.VisitOrBookingFound => "条件に当たらなくなった（先の予約か、作業の後の受診がある）。確かめて閉じてください",
                "no_longer_matching" when hasGuideReason => "次回の目安が変わったか、取り除かれた。先の予約がなく、受診が戻ったことも確かめられていない",
                "no_longer_matching" => "条件に当たらなくなった（受診があったか、予定が直された）。どちらかを確かめてから閉じてください",
                "matching" when task.VisitOrBookingFound => "作業の後に受診があるが、先の予約がない（次回の目安の日は過ぎたまま）",
                "matching" when onlyReasonRemains && expectedToday => "今日の予約があり、いまの条件には当たらない。その予約の受診は、まだ確かめられていない",
                "matching" when onlyReasonRemains => "いまの条件には当たらないが、拾った理由が残っている。先の予約がなく、受診が戻ったことも確かめられていない",
                "out_of_scope" => "管理対象から外れた",
                "unreadable" => "連携元で患者を読めない",
                _ => null,
            };
        }

        var uncovered = task.LabUncoveredCount;
        var current = uncovered > 0 ? $"この作業の理由にない、結果のない指示がほかに{uncovered}件ある" : null;
        var lastKnown = uncovered > 0 ? $"最後に確かめたときは、この作業の理由にない、結果のない指示がほかに{uncovered}件あった" : null;

        // 条件を使っていない・設定が読めない間は「結果を確かめた」で閉じられないので、閉じるよう促さない（12.8 の2）。
        var sentences = task.LastMatchState switch
        {
            "matching" => new[] { current },
            "no_longer_matching" when task.LabReasonsResolved =>
                ["この作業の指示は、すべて結果が結び付いたか、取り消された", labInUse ? "確かめて閉じてください" : null, current],
            "no_longer_matching" => ["この作業の指示は条件に当たらなくなったが、結果のないものがある（受診の取り消しか、日数の設定の変更）", current],
            "out_of_scope" => ["管理対象から外れた", lastKnown],
            "unreadable" => ["連携元で患者を読めない", lastKnown],
            _ => [],
        };
        var text = string.Join("。", sentences.OfType<string>());
        return text.Length == 0 ? null : text;
    }

    /// <summary>印の文を「いまの条件には当たらない」に分けうる作業か（開いた受診中断の作業で、印が matching、受診も先の予約も確かめていない）。</summary>
    private static bool MayHaveOnlyReason(TaskRow task) => task.Status == Open && !IsLab(task) && task.LastMatchState == "matching" && !task.VisitOrBookingFound;

    /// <summary>
    /// いま読んだ事実と設定で、どの条件にも当たらないのに、印が matching のままか（拾った理由が残っているか、今日の予約があるので当たらないだけ。7.3 の表の最後の2行）。抽出と同じ関数で決める。
    /// 最後の抽出の後に事実が変わって、印がもう合わないとき（予約が入った、など）は偽（次の抽出が印を直すまで、前の印のまま何も足さない）。
    /// 目安を読めなかった（<paramref name="guides"/> が null なのに条件を使っている）ときも偽。
    /// </summary>
    private static bool OnlyReasonRemains(DateOnly today, ExtractionSettings settings, PatientView view, TaskRow task, IEnumerable<TaskTriggerRow> triggers, NextVisitGuideFacts? guides)
    {
        if (!MayHaveOnlyReason(task) || view.Lookup is not { State: SourceState.Readable, Patient: { } patient } || (settings.NextVisitOverdueDays is not null && guides is null))
        {
            return false;
        }

        var open = new OpenVisitTask(CareDb.JapanDate(task.CreatedAt), triggers.Select(ExtractionService.ReasonOf).ToList());
        var now = ExtractionRules.Decide(today, settings, patient.Facts, view.Appointments, view.Encounters, guides, open, []);
        return now.Triggers.Count == 0 && now.Marks == new VisitTaskMarks(MatchState.Matching, false);
    }

    /// <summary>次回の目安のほかの条件（予定の超過・最終受診からの期間）だけで、いま当たっているか。当たっていれば、目安を読まなくても <see cref="OnlyReasonRemains"/> は偽と決まる。</summary>
    private static bool MatchesWithoutGuide(DateOnly today, ExtractionSettings settings, PatientView view, PatientFacts patient) =>
        ExtractionRules.Decide(today, settings with { NextVisitOverdueDays = null }, patient, view.Appointments, view.Encounters, null, null, []).Triggers.Count > 0;

    /// <summary>「閉じた後も」の欄の行の文。種類で分ける（missed-lab-follow-up.md 7.2）。受診中断では、いまの条件には当たらない患者も出る（next-visit-follow-up.md 5.6）ので、当たり続けていると言い切らない。</summary>
    private static string StillMatchingText(string kind) => CareCodes.Parse<CareTaskKind>(kind) switch
    {
        CareTaskKind.MissedVisitFollowUp => "閉じた後も条件に当たり続けているか、拾った理由が残っている（拾い直しの日数を使っていないか、まだ満たない）",
        CareTaskKind.MissedLabFollowUp => "対応済みにした指示に、まだ結び付いた結果がない",
        _ => throw new InvalidOperationException("知らない作業の種類です。"),
    };

    /// <summary>もう一方の種類の開いた作業（同じ患者。7.2 の otherOpenTasks）の1件。</summary>
    private static object OtherOpenTask(TaskRow task, StaffId me, IReadOnlyDictionary<StaffId, string> names, Func<StaffId, bool> valid) => new
    {
        taskId = task.Id,
        kind = task.Kind,
        assignee = task.AssigneeStaffId is { } a ? new { staffId = a.Value, displayName = names.GetValueOrDefault(a), valid = valid(a), isCurrentUser = a == me } : null,
    };

    /// <summary>連携元での状態の文。台帳の要確認（K1）と、患者の基本情報の札（care-enrollment.md 11.3）で同じ文を使う。</summary>
    internal static string SourceStateText(string state) => state switch
    {
        "not_found" => "連携元で患者が見つからない",
        "ambiguous" => "連携元で同じ番号の患者が複数いる",
        "inactive" => "連携元で使われていない記録",
        "deceased" => "連携元で死亡",
        "key_system_mismatch" => "連携元の構成と番号の種類が違う",
        "malformed" => "連携元の患者の記録の形が正しくない",
        "identity_mismatch" => "連携元の患者の生年月日が、登録のときに確かめた日と違う（別の人を指している可能性）",
        "identity_unconfirmed" => "登録のときの本人の確かめの記録がない",
        _ => state,
    };

    public static async Task<IResult> ListAsync(
        string? state, string? assignee, string? from, string? to, string? kind, string? metric, string? breakdown, CareDb care, CareSourceResolver sources,
        CareSettingStore settingsStore, IStaffDirectory staff, IAuditRecorder audit, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        CareMetricsEndpoints.MetricQuery? metricQuery = null;
        if (metric is not null)
        {
            metricQuery = CareMetricsEndpoints.ParseMetricQuery(metric, breakdown, state, assignee, kind, from, to, care.Today(), errors);
            if (metricQuery is null)
            {
                return Results.ValidationProblem(errors);
            }

            // 集計の数の絞り込みは、下の state・assignee・from・to の道を通らない（開いた作業と閉じた作業が混ざる）。
            (from, to) = (null, null);
        }
        else if (breakdown is not null)
        {
            errors["breakdown"] = ["metric と一緒に指定してください"];
        }

        var closedList = state switch
        {
            null or "open" => false,
            "closed" => true,
            _ => (bool?)null,
        };
        if (closedList is null)
        {
            errors["state"] = ["open か closed を指定してください"];
        }

        StaffId? assigneeStaff = null;
        if (assignee is not (null or "me" or "none"))
        {
            if (StaffId.TryParse(assignee, out var parsed))
            {
                assigneeStaff = parsed;
            }
            else
            {
                errors["assignee"] = ["me・none・職員のIDのどれかを指定してください"];
            }
        }

        if (kind is not null && !CareCodes.TryParse<CareTaskKind>(kind, out _))
        {
            errors["kind"] = ["作業の種類を指定してください"];
        }

        DateOnly? fromDate = null;
        DateOnly? toDate = null;
        foreach (var (name, text) in new[] { ("from", from), ("to", to) })
        {
            if (text is null)
            {
                continue;
            }

            if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                if (name == "from")
                {
                    fromDate = date;
                }
                else
                {
                    toDate = date;
                }
            }
            else
            {
                errors[name] = ["yyyy-MM-dd で指定してください"];
            }
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var db = care.Db;
        await care.UnitOfWork.BeginAsync(ct);
        var source = await sources.CurrentAsync(ct);
        var (settings, _) = await settingsStore.ReadExtractionSettingsAsync(ct);
        var query = closedList == true ? db.Tasks.AsNoTracking().Where(t => t.Status != Open) : db.Tasks.AsNoTracking().Where(t => t.Status == Open);
        var tasks = metricQuery is null
            ? await query.OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).ToListAsync(ct)
            : (await CareMetricsEndpoints.ReadTasksAsync(db, metricQuery.Period, ct))
                .Where(t => MetricsRules.Includes(metricQuery.Selector, t.Facts, metricQuery.Period))
                .Select(t => t.Row).ToList();
        tasks = tasks.Where(t =>
        {
            var on = CareDb.JapanDate(closedList == true ? t.ClosedAt ?? t.CreatedAt : t.CreatedAt);
            return (fromDate is null || on >= fromDate) && (toDate is null || on <= toDate);
        }).ToList();

        // 絞り込みの件数は、いつも開いた作業について数える。閉じた作業を読むときも、開いた作業を別に読んで数える
        // （K1 は［閉じた作業］を選んでいる間も、選んでいない絞り込みの件数を出す。12.4。PR #615 の画面の確認の必須5）。
        var openTasks = closedList == true || metricQuery is not null
            ? await db.Tasks.AsNoTracking().Where(t => t.Status == Open).ToListAsync(ct) // 期間（from・to）は閉じた日の範囲なので、開いた作業の件数には当てない（K1 の開いた作業の読みも期間を付けない）
            : tasks;
        // 同じ患者のもう一方の作業を出すために、開いた作業の全部を読む（絞り込み・期間で落とさない。missed-lab-follow-up.md 7.2）。
        var allOpen = await db.Tasks.AsNoTracking().Where(t => t.Status == Open).OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).ToListAsync(ct);
        var openByKey = allOpen.ToLookup(t => (t.PatientKeySystem, t.PatientKeyValue));
        var assigneeIds = tasks.Concat(openTasks).Concat(allOpen).Select(t => t.AssigneeStaffId).OfType<StaffId>().Distinct().ToList();
        var assigneeStates = await staff.GetStaffOperationStatesAsync(assigneeIds, Operation.CareTaskHandle, ct);
        var me = care.CurrentStaff;
        bool Unassigned(TaskRow t) => t.AssigneeStaffId is not { } a || !assigneeStates.GetValueOrDefault(a);

        // 絞り込みごとの件数（K1 は選んでいない絞り込みの件数もいつも出す。12.4）。判定は下の assignee=none・me と同じ。
        var counts = new { all = openTasks.Count, unassigned = openTasks.Count(Unassigned), mine = openTasks.Count(t => t.AssigneeStaffId == me) };
        tasks = assignee switch
        {
            "me" => tasks.Where(t => t.AssigneeStaffId == me).ToList(),
            // 担当なしと、担当が無効（いまの医療機関の職員でない・作業を扱う操作を持たない）の作業（CASE-02-R9・S3。6.6節）
            "none" => tasks.Where(Unassigned).ToList(),
            _ when assigneeStaff is { } s => tasks.Where(t => t.AssigneeStaffId == s).ToList(),
            _ => tasks,
        };

        // 種類の絞り込み（missed-lab-follow-up.md 7.2）。件数（counts）には当てない。
        tasks = kind is null ? tasks : tasks.Where(t => t.Kind == kind).ToList();

        var taskIds = tasks.Select(t => t.Id).ToList();
        var triggers = (await db.TaskTriggers.AsNoTracking().Where(t => taskIds.Contains(t.TaskId)).ToListAsync(ct)).ToLookup(t => t.TaskId);
        var enrollmentIds = tasks.Select(t => t.EnrollmentId).Distinct().ToList();
        var identities = await db.Enrollments.AsNoTracking().Where(e => enrollmentIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.IdentityBirthDate, ct);
        var contacts = (await db.ContactAttempts.AsNoTracking().Where(c => taskIds.Contains(c.TaskId)).ToListAsync(ct)).ToLookup(c => c.TaskId);

        // 閉じた後も条件に当たり続けている患者（6.4節）と、台帳の要確認（6.7節）
        // 種類ごとに1行で、同じ患者が両方に出てよい（missed-lab-follow-up.md 7.2）。
        var stillEnrollments = await CareMetricsEndpoints.StillMatching(db).OrderBy(e => e.StartedAt).ThenBy(e => e.Id).ToListAsync(ct);
        var stillIds = stillEnrollments.SelectMany(e => new[] { e.StillMatchingClosedTaskId, e.StillMatchingClosedLabTaskId }).OfType<Guid>().ToList();
        var stillTasks = await db.Tasks.AsNoTracking().Where(t => stillIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var stillMatching = stillEnrollments
            .SelectMany(e => new[] { e.StillMatchingClosedTaskId, e.StillMatchingClosedLabTaskId }.OfType<Guid>().Select(id => (Enrollment: e, Task: stillTasks[id]))).ToList();
        var needsCheck = await CareMetricsEndpoints.NeedsCheck(db).OrderBy(e => e.StartedAt).ToListAsync(ct);
        var sinceRuns = needsCheck.Select(e => e.SourceStateSinceRunId).OfType<Guid>().ToList();
        var sinceDates = await db.ExtractionRuns.AsNoTracking().Where(r => sinceRuns.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.AsOfDate, ct);
        var markRuns = tasks.Select(t => t.LastRunId).OfType<Guid>().Distinct().ToList();
        var markDates = await db.ExtractionRuns.AsNoTracking().Where(r => markRuns.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.AsOfDate, ct);
        var names = await staff.GetDisplayNamesAsync(
            assigneeIds.Concat(needsCheck.Select(e => e.PrimaryStaffId).OfType<StaffId>()).Distinct().ToList(), ct);
        var lastRun = await db.ExtractionRuns.AsNoTracking().OrderByDescending(r => r.RunAt).FirstOrDefaultAsync(ct);
        audit.Record(new AuditEvent(AuditAction.CareTasksListed, AuditOutcome.Succeeded));
        await care.UnitOfWork.CommitAsync(ct);

        var today = care.Today();

        // 同じ患者が2種類の作業・「閉じた後も」の行に出ても、連携元は1回だけ読む（登録のときの生年月日が違えば、照らしの結果が違うので分ける）。
        var views = new Dictionary<(SourcePatientKey, DateOnly?), PatientView>();
        async Task<PatientView> PatientAsync(SourcePatientKey key, DateOnly? identityBirthDate)
        {
            if (!views.TryGetValue((key, identityBirthDate), out var known))
            {
                known = await ReadPatientAsync(source, key, identityBirthDate, settings.VisitClasses, today, ct);
                views.Add((key, identityBirthDate), known);
            }

            return known;
        }

        // 「いまの条件には当たらないが、拾った理由が残っている」を分けるための目安は、要る患者の分だけをまとめて1回で読む（作業ごとに読まない）。
        // 目安のほかの条件だけで当たる患者は、目安を読んでも文が変わらないので読まない（読むと、本体の側に患者ごとの閲覧の記録が残る。ADR-0064 の影響）。
        var guides = new Dictionary<SourcePatientHandle, NextVisitGuideFacts>();
        if (source is not null && settings.NextVisitOverdueDays is not null)
        {
            var handles = new List<SourcePatientHandle>();
            foreach (var task in tasks.Where(MayHaveOnlyReason))
            {
                var view = await PatientAsync(SourcePatientKey.FromStored(task.PatientKeySystem, task.PatientKeyValue), identities.GetValueOrDefault(task.EnrollmentId));
                if (view.Lookup is { State: SourceState.Readable, Patient: { } patient } && !MatchesWithoutGuide(today, settings, view, patient.Facts))
                {
                    handles.Add(patient.Handle);
                }
            }

            guides = await GuidesOfAsync(source, handles.Distinct().ToList(), today, ct);
        }

        var items = new List<object>();
        foreach (var task in tasks)
        {
            var key = SourcePatientKey.FromStored(task.PatientKeySystem, task.PatientKeyValue);
            var view = await PatientAsync(key, identities.GetValueOrDefault(task.EnrollmentId));
            var hasGuideReason = HasGuideReason(triggers[task.Id]);
            var onlyReason = OnlyReasonRemains(today, settings, view, task, triggers[task.Id], view.Lookup?.Patient is { } p ? guides.GetValueOrDefault(p.Handle) : null);
            var attempts = contacts[task.Id].ToList();
            var retracted = attempts.Where(a => a.EntryKind == "retraction").Select(a => a.EnteredInErrorOf).ToHashSet();
            var counted = attempts.Where(a => a.EntryKind == "attempt" && !retracted.Contains(a.Id)).OrderBy(a => a.AttemptedAt).ThenBy(a => a.RecordedAt).ToList();
            items.Add(new
            {
                taskId = task.Id,
                version = task.Version,
                kind = task.Kind,
                status = task.Status,
                patient = view.Patient,
                triggers = triggers[task.Id].OrderBy(t => t.Seq).Select(TriggerBody).ToList(),
                lastVisitDate = view.LastVisitDate,
                lastAppointment = view.LastAppointment,
                assignee = task.AssigneeStaffId is { } a
                    ? new { staffId = a.Value, displayName = names.GetValueOrDefault(a), valid = assigneeStates.GetValueOrDefault(a), isCurrentUser = a == me }
                    : null,
                contactCount = counted.Count,
                lastContactResult = counted.LastOrDefault()?.Result,
                matchState = task.LastMatchState,
                matchStateText = MatchStateText(task, hasGuideReason, onlyReason, ExtractionRules.IsExpectedToday(today, view.Appointments), settings.LabOverdueDays is not null),
                visitConfirmable = VisitConfirmable(task, hasGuideReason),
                matchStateAsOf = task.LastRunId is { } markRun && markDates.TryGetValue(markRun, out var markedOn) ? CareInput.Iso(markedOn) : null,
                uncoveredOrderCount = IsLab(task) ? task.LabUncoveredCount : (int?)null,
                labReasonsResolved = IsLab(task) ? task.LabReasonsResolved : (bool?)null,
                otherOpenTasks = openByKey[(task.PatientKeySystem, task.PatientKeyValue)].Where(t => t.Kind != task.Kind)
                    .Select(t => OtherOpenTask(t, me, names, s => assigneeStates.GetValueOrDefault(s))).ToList(),
                createdAt = task.CreatedAt,
                closedAt = task.ClosedAt,
                outcome = task.Outcome,
            });
        }

        // 閉じた後も条件に当たり続けている患者の行にも、一覧の行と同じ形の患者の表示を付ける（読めなければ患者IDと理由だけ。12.11 の5）。
        var stillPatients = new List<object>();
        foreach (var (e, _) in stillMatching)
        {
            stillPatients.Add((await PatientAsync(SourcePatientKey.FromStored(e.PatientKeySystem, e.PatientKeyValue), e.IdentityBirthDate)).Patient);
        }

        return Results.Ok(new
        {
            items,
            counts,
            stillMatchingAfterClose = stillMatching.Select((s, i) => new
            {
                enrollmentId = s.Enrollment.Id,
                patientKey = new { system = s.Enrollment.PatientKeySystem, value = s.Enrollment.PatientKeyValue },
                patient = stillPatients[i],
                kind = s.Task.Kind,
                closedTaskId = s.Task.Id,
                closedStatus = s.Task.Status,
                closedOutcome = s.Task.Outcome,
                closedAt = s.Task.ClosedAt,
                text = StillMatchingText(s.Task.Kind),
            }).ToList(),
            enrollmentsToCheck = needsCheck.Select(e => new
            {
                enrollmentId = e.Id,
                version = e.Version,
                patientKey = new { system = e.PatientKeySystem, value = e.PatientKeyValue },
                state = e.LastSourceState,
                stateText = SourceStateText(e.LastSourceState!),
                sinceDate = e.SourceStateSinceRunId is { } run && sinceDates.TryGetValue(run, out var date) ? CareInput.Iso(date) : null,
                primaryStaff = e.PrimaryStaffId is { } p ? new { staffId = p.Value, displayName = names.GetValueOrDefault(p) } : null,
                startedAt = e.StartedAt, // 登録の開始日（K8 の手がかり。12.7）


                // 開いた作業の全部（種類つき）。1つだけ選ぶと、もう一方の作業が要確認の欄から見えなくなる（REQ-802 の4、HZ-230）。
                openTasks = openByKey[(e.PatientKeySystem, e.PatientKeyValue)].Select(t => new { taskId = t.Id, kind = t.Kind }).ToList(),
            }).ToList(),
            lastRun = lastRun is null ? null : RunBody(lastRun, null),
            ranToday = lastRun is not null && lastRun.AsOfDate == today && lastRun.Outcome == "completed",

            // 当てた集計の数の絞り込み（なければ null）。画面は、何の一覧かを要求の控えでなくこれから出す（care-metrics.md 6.2）。
            metric = metricQuery is null ? null : new
            {
                code = CareCodes.Code(metricQuery.Selector.Metric),
                kind = CareCodes.Code(metricQuery.Selector.Kind),
                breakdown = metricQuery.Breakdown,
                from = CareInput.Iso(metricQuery.Period.From),
                to = CareInput.Iso(metricQuery.Period.To),
            },
        });
    }

    // ---- 詳細（GET /tasks/{taskId}） ----

    public static async Task<IResult> DetailAsync(
        Guid taskId, CareDb care, CareSourceResolver sources, CareSettingStore settingsStore, IStaffDirectory staff, IAuditRecorder audit, CancellationToken ct)
    {
        var db = care.Db;
        await care.UnitOfWork.BeginAsync(ct);
        var task = await db.Tasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return CareInput.NotFound();
        }

        var source = await sources.CurrentAsync(ct);
        var (settings, settingSources) = await settingsStore.ReadExtractionSettingsAsync(ct);
        var key = SourcePatientKey.FromStored(task.PatientKeySystem, task.PatientKeyValue);
        var others = await db.Tasks.AsNoTracking()
            .Where(t => t.Status == Open && t.PatientKeySystem == task.PatientKeySystem && t.PatientKeyValue == task.PatientKeyValue && t.Kind != task.Kind)
            .OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).ToListAsync(ct);
        var markedOn = task.LastRunId is { } markRun ? await db.ExtractionRuns.AsNoTracking().Where(r => r.Id == markRun).Select(r => (DateOnly?)r.AsOfDate).SingleOrDefaultAsync(ct) : null;
        var closedLabs = IsLab(task) && task.Status == Open && settings.LabOverdueDays is not null ? await ClosedLabTasks.OfPatientAsync(care, key, ct) : [];
        var triggers = await db.TaskTriggers.AsNoTracking().Where(t => t.TaskId == taskId).OrderBy(t => t.Seq).ToListAsync(ct);
        var enrollment = await db.Enrollments.AsNoTracking().SingleAsync(e => e.Id == task.EnrollmentId, ct);
        var identityBirthDate = enrollment.IdentityBirthDate;
        var assignments = await db.TaskAssignments.AsNoTracking().Where(a => a.TaskId == taskId).OrderBy(a => a.ChangedAt).ThenBy(a => a.Id).ToListAsync(ct);
        var attempts = await db.ContactAttempts.AsNoTracking().Where(c => c.TaskId == taskId).OrderBy(c => c.RecordedAt).ThenBy(c => c.Id).ToListAsync(ct);
        var staffIds = assignments.SelectMany(a => new[] { a.FromStaffId, a.ToStaffId, a.ChangedBy })
            .Concat(attempts.Select(a => (StaffId?)a.RecordedBy)).Append(task.AssigneeStaffId).Append(task.ClosedBy).Append(enrollment.PrimaryStaffId)
            .Concat(others.Select(t => t.AssigneeStaffId))
            .OfType<StaffId>().Distinct().ToList();
        var names = await staff.GetDisplayNamesAsync(staffIds, ct);
        var assigneeValid = task.AssigneeStaffId is { } current && await staff.CanStaffPerformAsync(current, Operation.CareTaskHandle, ct);
        var otherStates = await staff.GetStaffOperationStatesAsync(others.Select(t => t.AssigneeStaffId).OfType<StaffId>().Distinct().ToList(), Operation.CareTaskHandle, ct);
        audit.Record(new AuditEvent(AuditAction.CareTaskViewed, AuditOutcome.Succeeded) { Target = new AuditTarget(AuditTargetType.CareTask, new AuditTargetId(taskId)) });
        await care.UnitOfWork.CommitAsync(ct);

        object? StaffRef(StaffId? id) => id is { } s ? new { staffId = s.Value, displayName = names.GetValueOrDefault(s) } : null;
        var today = care.Today();
        var view = await ReadPatientAsync(source, key, identityBirthDate, settings.VisitClasses, today, ct);
        // 台帳の登録を終えた患者の、もう閉じた作業では、目安を読まない（ADR-0064 の決定9。ほかの理由より先に決め、連携元に送らない）。開いた作業は、登録を終えていても連絡が残りうるので読む。
        var guide = IsLab(task) ? null
            : task.Status != Open && enrollment.Status != Active ? GuideView.NotRead("enrollment-ended")
            : await ReadGuideAsync(source, view, settings, settingSources, today, ct);
        var hasGuideReason = HasGuideReason(triggers);
        var labs = IsLab(task) ? await ReadLabsAsync(source, view, task, triggers, settings, settingSources, closedLabs, today, ct) : null;
        var retractions = attempts.Where(a => a.EntryKind == "retraction").ToDictionary(a => a.EnteredInErrorOf!.Value);
        return Results.Ok(new
        {
            taskId = task.Id,
            version = task.Version,
            kind = task.Kind,
            status = task.Status,
            patient = view.Patient,
            phone = view.Phone,
            triggers = triggers.Select(TriggerBody).ToList(),
            lastVisitDate = view.LastVisitDate,
            lastAppointment = view.LastAppointment,
            appointments = view.Appointments.OrderBy(a => a.Start).Select(a => new
            {
                appointmentRef = a.Ref.Value, date = CareInput.Iso(a.StartDate), start = CareDb.JapanIso(a.Start), status = a.State.FhirCode(), cancelReason = a.CancelReason,
            }).ToList(),
            assignee = task.AssigneeStaffId is { } assigned
                ? new { staffId = assigned.Value, displayName = names.GetValueOrDefault(assigned), valid = assigneeValid, isCurrentUser = assigned == care.CurrentStaff }
                : null,
            assignments = assignments.Select(a => new
            {
                kind = a.Kind, from = StaffRef(a.FromStaffId), to = StaffRef(a.ToStaffId), memo = a.Memo, changedAt = a.ChangedAt, changedBy = StaffRef(a.ChangedBy),
            }).ToList(),
            contacts = attempts.Where(a => a.EntryKind == "attempt").Select(a => new
            {
                attemptId = a.Id,
                attemptedAt = a.AttemptedAt,
                method = a.Method,
                result = a.Result,
                note = a.Note,
                recordedAt = a.RecordedAt,
                recordedBy = StaffRef(a.RecordedBy),
                retraction = retractions.TryGetValue(a.Id, out var r) ? new { reason = r.Note, recordedAt = r.RecordedAt, recordedBy = StaffRef(r.RecordedBy) } : null,
            }).ToList(),
            matchState = task.LastMatchState,
            matchStateText = MatchStateText(task, hasGuideReason, OnlyReasonRemains(today, settings, view, task, triggers, guide?.Facts),
                ExtractionRules.IsExpectedToday(today, view.Appointments), settings.LabOverdueDays is not null),
            visitConfirmable = VisitConfirmable(task, hasGuideReason),
            matchStateAsOf = markedOn is { } marked ? CareInput.Iso(marked) : null,
            uncoveredOrderCount = IsLab(task) ? task.LabUncoveredCount : (int?)null,
            labReasonsResolved = IsLab(task) ? task.LabReasonsResolved : (bool?)null,
            otherOpenTasks = others.Select(t => OtherOpenTask(t, care.CurrentStaff, names, s => otherStates.GetValueOrDefault(s))).ToList(),

            // 検査の指示と結果の有無（検査漏れだけ。missed-lab-follow-up.md 7.2）。連携元をその場で読んだ値で、保存しない。検査の名前は返さない。
            labReadable = labs?.Readable,
            labUnreadableReason = labs?.UnreadableReason,
            labOrders = labs?.Orders,
            resultsWithoutOrderCount = labs?.ResultsWithoutOrder,

            // いまの次回の目安（受診中断だけ。next-visit-follow-up.md 7.3）。連携元をその場で読んだ値で、保存しない。メモ・医師の名前は返さない（読みの口が出さない）。
            nextVisitGuide = guide?.Body,
            createdAt = task.CreatedAt,
            outcome = task.Outcome,
            outcomeAppointmentRef = task.OutcomeAppointmentRef,
            cancelReason = task.CancelReason,
            closedAt = task.ClosedAt,
            closedBy = StaffRef(task.ClosedBy),
            closeNote = task.CloseNote,

            // 台帳の登録（12.11 の6）。K6 で台帳も終えるときの版は、いま描いているこの応答の version から取る（12.5 の6）。
            enrollment = new
            {
                enrollmentId = enrollment.Id, version = enrollment.Version, status = enrollment.Status, primaryStaff = StaffRef(enrollment.PrimaryStaffId),
                startedAt = enrollment.StartedAt,
            },

            // サーバーの今日（日本時間）。K6 の予約の候補（今日以後）を画面の時計で決めない。
            serverToday = CareInput.Iso(today),
        });
    }

    /// <summary>作業の詳細に出すいまの目安（7.3）と、印の文を決めるための読んだ事実（読めなければ null）。</summary>
    private sealed record GuideView(object Body, NextVisitGuideFacts? Facts)
    {
        /// <summary>読めない。値はすべて null（「目安なし」と区別する）。</summary>
        public static GuideView NotRead(string reason) => new(new
        {
            readable = false, unreadableReason = reason, state = (string?)null, overdue = (bool?)null, baseDate = (string?)null, targetDate = (string?)null,
            category = (string?)null, latestVisitAfterBase = (string?)null,
        }, null);
    }

    /// <summary>
    /// 作業の患者のいまの目安をその場で読む（next-visit-follow-up.md 7.3）。C1・C2 だけで拾った作業でも読む（連絡する人が、まだ早い電話か・医師が次回を出さないとしたかを知るため）。
    /// 台帳の登録を終えた患者の閉じた作業では、この関数を呼ばない。条件を使っていない・設定が読めない・患者を読めない・本人の照らしに合わない・連携元の状態が「読める」以外のときは、目安の読みを送らない。
    /// </summary>
    private static async Task<GuideView> ReadGuideAsync(
        CareSource? source, PatientView view, ExtractionSettings settings, IReadOnlyDictionary<string, CareSettingSource> settingSources, DateOnly today, CancellationToken ct)
    {
        if (settings.NextVisitOverdueDays is not { } overdue)
        {
            return GuideView.NotRead(settingSources.GetValueOrDefault(CareSettingKeys.NextVisitOverdueDays) == CareSettingSource.FailSafe ? "setting-unreadable" : "condition-not-in-use");
        }

        if (view.UnreadableReason is { } reason)
        {
            return GuideView.NotRead(reason);
        }

        if (source is null || view.Lookup is not { State: SourceState.Readable, Patient: { } patient })
        {
            return GuideView.NotRead("source-state");
        }

        SourceNextVisitHistory history;
        try
        {
            history = (await ReadGuidesAsync(source, [patient.Handle], today, ct)).Single();
        }
        catch (ClinicalSourceUnavailableException)
        {
            return GuideView.NotRead("source-unavailable");
        }

        if (history is not SourceNextVisitHistory.Read guide || guide.Patient != patient.Handle)
        {
            return GuideView.NotRead(history is SourceNextVisitHistory.Malformed ? "malformed" : "source-unavailable");
        }

        var counted = view.Encounters.Where(e => ExtractionRules.IsCountedEncounter(e, settings.VisitClasses)).ToList();
        var now = NextVisitRules.Evaluate(today, guide.Facts, view.Appointments, counted);
        return new GuideView(new
        {
            readable = true,
            unreadableReason = (string?)null,
            state = now switch
            {
                { BaseDate: null } => "none",
                { Guide: null } => "withdrawn",
                { Booking: NextVisitBooking.Booked } => "booked",
                { Booking: NextVisitBooking.NoShowOnly } => "noshow_only",
                _ => "unbooked",
            },
            overdue = now.ElapsedDays is { } elapsed ? elapsed >= overdue : (bool?)null,
            baseDate = now.BaseDate is { } on ? CareInput.Iso(on) : null,
            targetDate = now.Guide?.TargetDate is { } target ? CareInput.Iso(target) : null,
            category = now.Booking switch
            {
                NextVisitBooking.NotBooked => "not_booked",
                NextVisitBooking.Cancelled => "cancelled",
                _ => null,
            },
            latestVisitAfterBase = now.LatestVisitAfterBase is { } visit ? CareInput.Iso(visit) : null,
        }, guide.Facts);
    }

    /// <summary>目安を遡る期間と、予定を読んだ範囲の始まりは、抽出と同じにする。</summary>
    private static Task<IReadOnlyList<SourceNextVisitHistory>> ReadGuidesAsync(CareSource source, IReadOnlyList<SourcePatientHandle> patients, DateOnly today, CancellationToken ct) =>
        source.Source.ReadNextVisitGuidesAsync(patients, today.AddDays(-NextVisitRules.LookbackDays), today.AddDays(-ExtractionRules.LookbackDays), ct);

    /// <summary>一覧の印の文のための目安。読めなかった患者は入れない（文を足さないだけで、一覧は出す）。</summary>
    private static async Task<Dictionary<SourcePatientHandle, NextVisitGuideFacts>> GuidesOfAsync(CareSource source, List<SourcePatientHandle> patients, DateOnly today, CancellationToken ct)
    {
        if (patients.Count == 0)
        {
            return [];
        }

        try
        {
            return (await ReadGuidesAsync(source, patients, today, ct)).OfType<SourceNextVisitHistory.Read>().ToDictionary(r => r.Patient, r => r.Facts);
        }
        catch (ClinicalSourceUnavailableException)
        {
            return [];
        }
    }

    /// <summary>作業の詳細に出す、検査の指示と結果の有無（7.2）。読めなければ理由だけを持ち、0件・空の一覧と区別する。</summary>
    private sealed record LabView(bool Readable, string? UnreadableReason, IReadOnlyList<object>? Orders, int? ResultsWithoutOrder)
    {
        public static LabView NotRead(string reason) => new(false, reason, null, null);
    }

    /// <summary>
    /// 作業の患者の検査をその場で読む（missed-lab-follow-up.md 4.4・7.2・12.8 の1）。条件を使っていない・設定が読めない・患者を読めない・連携元の状態が「読める」以外
    /// （死亡・使われていない記録）のときは、検査の読みを送らない。登録が終わっているかは見ない（抽出が拾わなくなった指示が、どこにも出なくなるため）。
    /// </summary>
    private static async Task<LabView> ReadLabsAsync(
        CareSource? source, PatientView view, TaskRow task, List<TaskTriggerRow> triggers, ExtractionSettings settings,
        IReadOnlyDictionary<string, CareSettingSource> settingSources, IReadOnlyList<ClosedLabTask> closed, DateOnly today, CancellationToken ct)
    {
        if (settings.LabOverdueDays is not { } overdue)
        {
            return LabView.NotRead(settingSources.GetValueOrDefault(CareSettingKeys.LabOverdueDays) == CareSettingSource.FailSafe ? "setting-unreadable" : "condition-not-in-use");
        }

        if (view.UnreadableReason is { } reason)
        {
            return LabView.NotRead(reason);
        }

        if (source is null || view.Lookup is not { State: SourceState.Readable, Patient: { } patient })
        {
            return LabView.NotRead("source-state");
        }

        SourceLabHistory history;
        try
        {
            history = (await source.Source.ReadLabHistoriesAsync([patient.Handle], today.AddDays(-ExtractionRules.LookbackDays), ct)).Single();
        }
        catch (ClinicalSourceUnavailableException)
        {
            return LabView.NotRead("source-unavailable");
        }

        if (history is not SourceLabHistory.Read lab || lab.Patient != patient.Handle)
        {
            return LabView.NotRead(history is SourceLabHistory.Malformed ? "malformed" : "source-unavailable");
        }

        var statuses = LabRules.Evaluate(today, overdue, settings.VisitClasses, lab.Orders, lab.Reports ?? [], view.Encounters);
        var byRef = statuses.ToDictionary(s => s.Order.Ref, StringComparer.Ordinal);
        var reasons = triggers.Select(t => (Ref: t.ReferenceRef!, t.ReferenceDate)).ToList();
        object Row(LabOrderStatus? s, string coverage, DateOnly? storedBasis = null)
        {
            var known = s is not null && s.Standing != LabOrderStanding.Unknown;
            var basis = known ? s!.BasisDate : storedBasis; // 確かめられない指示には、拾ったときの基準の日だけを出す（どの指示かが分かるように）
            return new
            {
                orderedOn = known ? CareInput.Iso(s!.Order.FinalizedOn) : null,
                due = known ? (s!.Order.OccurrenceDate is null ? "next_visit" : "dated") : null,
                basisDate = basis is { } b ? CareInput.Iso(b) : null,
                elapsedDays = known && basis is { } from ? today.DayNumber - from.DayNumber : (int?)null,
                state = (known ? s!.Standing : LabOrderStanding.Unknown) switch
                {
                    LabOrderStanding.NoResult => "no_result",
                    LabOrderStanding.ResultLinked => "result_linked",
                    LabOrderStanding.OrderEnded => "order_ended",
                    _ => "unknown",
                },
                coverage,
                linkedCollectedOn = known && s!.LinkedCollectedOn is { } collected ? CareInput.Iso(collected) : null,
            };
        }

        var rows = reasons.Select(r => Row(byRef.GetValueOrDefault(r.Ref), "in_task", r.ReferenceDate)).ToList();
        if (task.Status == Open)
        {
            // 閉じた作業では理由の指示だけ（閉じた後の漏れは、新しい作業か「閉じた後も」に出る）。
            var refs = reasons.Select(r => r.Ref).ToHashSet(StringComparer.Ordinal);
            var outside = statuses.Where(s => s.Matches && !refs.Contains(s.Order.Ref)).OrderBy(s => s.BasisDate).ThenBy(s => s.Order.Ref, StringComparer.Ordinal)
                .Select(s => (Status: s, Settled: LabRules.IsSettled(today, settings, s, closed, view.Appointments))).ToList();
            rows.AddRange(outside.Where(x => !x.Settled).Select(x => Row(x.Status, "uncovered")));
            rows.AddRange(outside.Where(x => x.Settled).Select(x => Row(x.Status, "settled")));
        }

        // 指示を選ばずに患者へ結び付けた報告の数。いつから数えるか（理由の指示の最も早い確定日）を決められない・報告を読んでいないときは null（0件と分ける）。
        var reasonOrders = reasons.Select(r => byRef.GetValueOrDefault(r.Ref)?.Order).ToList();
        int? withoutOrder = lab.Reports is { } reports && reasonOrders.All(o => o is not null)
            ? reports.Count(r => r.OrderRef is null && r.CollectedOn >= reasonOrders.Min(o => o!.FinalizedOn))
            : null;
        return new LabView(true, null, rows, withoutOrder);
    }

    // ---- 担当の候補（GET /staff-candidates） ----

    /// <summary>
    /// 担当の候補：この医療機関の、作業を扱える（care.task.handle）職員（12.11 の4）。職員ID・表示名・職種だけを返し、ログインに使う利用者IDは返さない
    /// （PR #581 の申し送り。応答が画面やログに残っても、ログインの手がかりにしない）。
    /// </summary>
    public static async Task<IResult> StaffCandidatesAsync(CareDb care, IStaffDirectory staff, CancellationToken ct)
    {
        await care.UnitOfWork.BeginAsync(ct);
        var rows = await staff.ListStaffWithOperationAsync(Operation.CareTaskHandle, ct);
        await care.UnitOfWork.RollbackAsync(ct);
        return Results.Ok(new
        {
            items = rows.Select(r => new { staffId = r.StaffId.Value, displayName = r.DisplayName, roles = r.Roles, isCurrentUser = r.StaffId == care.CurrentStaff }).ToList(),
        });
    }

    // ---- FHIR の Task の形（GET /tasks/{taskId}/fhir） ----

    public static async Task<IResult> FhirAsync(Guid taskId, CareDb care, IStaffDirectory staff, IAuditRecorder audit, CancellationToken ct)
    {
        await care.UnitOfWork.BeginAsync(ct);
        var task = await care.Db.Tasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return CareInput.NotFound();
        }

        string? owner = null;
        if (task.AssigneeStaffId is { } assignee)
        {
            owner = (await staff.GetDisplayNamesAsync([assignee], ct)).GetValueOrDefault(assignee);
        }

        audit.Record(new AuditEvent(AuditAction.CareTaskViewed, AuditOutcome.Succeeded) { Target = new AuditTarget(AuditTargetType.CareTask, new AuditTargetId(taskId)) });
        await care.UnitOfWork.CommitAsync(ct);
        var json = CareSupportCodeSystems.ToFhirTaskJson(
            task.Id, CareCodes.Parse<CareTaskKind>(task.Kind), CareCodes.Parse<CareTaskStatus>(task.Status),
            SourcePatientKey.FromStored(task.PatientKeySystem, task.PatientKeyValue), owner, task.CreatedAt);
        return Results.Text(json, "application/fhir+json", System.Text.Encoding.UTF8);
    }
}
