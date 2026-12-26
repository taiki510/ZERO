using Microsoft.Extensions.Logging;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Orders;
using Zero.Modules.Records;

namespace Zero.Modules.Documents;

/// <summary>出所1つの、文書の患者の値としての今の状態（documents.md 6.7）。</summary>
/// <param name="Code"><see cref="SourceStateCodes"/>。</param>
/// <param name="Copy">その出所から作る写し。検査結果は今の値のときだけ（それ以外は写しを作らない）。</param>
/// <param name="CurrentRef">同じ項目の今の値の出所（あれば）。</param>
internal sealed record SourceFacts(string Code, SourceCopy? Copy = null, SourceRef? CurrentRef = null)
{
    /// <summary>今の値の写し（医師に見せる補い。訂正されたときに引く）。</summary>
    public SourceCopy? Current { get; init; }

    /// <summary>報告が確認済みか（差し込み・確定の条件。6.4・6.5）。渡せるかは <see cref="LinkReviewMissing"/> で見る。</summary>
    public bool Reviewed { get; init; } = true;

    /// <summary>
    /// 検査結果の今の結び付けで確認した医師がいないか（6.8 の表の7）。結び付けが生きている（current・superseded）ときだけ真になる。
    /// 報告の状態（<see cref="Reviewed"/>）で見ると、同じ報告の別の項目が訂正されただけの文書まで渡せなくなる。
    /// </summary>
    public bool LinkReviewMissing { get; init; }

    /// <summary>病名・処方の、差し込んだ版より後に、誤りの訂正があったか（転帰などの更新では真にならない）。検査結果・予診の superseded は、いつも訂正。</summary>
    public bool CorrectedSince { get; init; } = true;

    /// <summary>取り込めていない訂正（知らせ <c>lab_blocked_correction</c> の相手）。</summary>
    public Guid? BlockedRejectionId { get; init; }

    public DateTimeOffset? LastUnlinkedAt { get; init; }

    public int? CurrentVersionNumber { get; init; }

    /// <summary>予診の測定の項目（様式の欄の対応を照らす）。</summary>
    public Guid? MeasurementItemId { get; init; }

    /// <summary>血圧の組が、同じ予診の版の上と下か。</summary>
    public bool IsBloodPressurePair { get; init; }

    /// <summary>血圧の上か下の、1つだけの値か。</summary>
    public bool IsHalfOfBloodPressure { get; init; }

    public static readonly SourceFacts Unknown = new(SourceStateCodes.Unknown);
    public static readonly SourceFacts NotOfPatient = new(SourceStateCodes.NotOfPatient);
}

/// <summary>候補の1行（6.3）。</summary>
internal sealed record CandidateRow(SourceCopy Copy, DateOnly Date, DateTimeOffset? At, string? SourceName, bool Insertable, string? Reason);

/// <summary>欄1つの候補。続きは <paramref name="NextBefore"/> を <c>before</c> に渡して読む。</summary>
internal sealed record FieldCandidates(TemplateField Field, IReadOnlyList<CandidateRow> Rows, bool Truncated, DateOnly? NextBefore);

/// <summary>読みの口が件数で切ったときの、口が返した行の最も古い日と、返した行が1日のものだけか。</summary>
internal readonly record struct ReadCut(DateOnly Oldest, bool OnlyDay)
{
    public static ReadCut? Of(IEnumerable<DateOnly> days) => days.Distinct().ToList() is { Count: > 0 } all ? new ReadCut(all.Min(), all.Count == 1) : null;
}

/// <summary>
/// 出所（予診・検査結果・病名・処方）を、持ち主のモジュールの公開の口からだけ読む（documents.md 4・6.3・6.7）。患者は、いつも文書の行の患者を渡す。
/// 口の側で DB の失敗が起きたときは、呼び出し側のトランザクションを生かしたまま「読めない」を返す（「ない」「今の値」と読ませない）。
/// </summary>
internal sealed partial class SourceReader(
    IQuotablePreinterviewValues preinterviews, IQuotableLabValues labs, IQuotableOrders orders, IUnitOfWork unitOfWork, ILogger<SourceReader> logger)
{
    private const string Savepoint = "document_sources";

    /// <summary>読めなければ null。読みを要求の取り消しで切ったときは例外のまま。</summary>
    private async Task<T?> TryReadAsync<T>(Func<Task<T>> read, CancellationToken ct)
        where T : class
    {
        await unitOfWork.BeginAsync(ct);
        await unitOfWork.Transaction.SaveAsync(Savepoint, ct);
        try
        {
            var result = await read();
            await unitOfWork.Transaction.ReleaseAsync(Savepoint, ct);
            return result;
        }
        catch (PostgresException ex) when (!ct.IsCancellationRequested)
        {
            await unitOfWork.Transaction.RollbackAsync(Savepoint, ct);
            LogUnreadable(logger, ex.SqlState);
            return null;
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "文書の出所を読めませんでした（SQLSTATE {SqlState}）")]
    private static partial void LogUnreadable(ILogger logger, string sqlState);

    /// <summary>出所の集まりの今の状態。渡した出所は、すべて結果に入る（口が答えなかったものは unknown）。</summary>
    public async Task<IReadOnlyDictionary<SourceRef, SourceFacts>> StatesAsync(PatientId patient, IEnumerable<SourceRef> sources, CancellationToken ct)
    {
        var refs = sources.ToHashSet();
        var result = await ReadStatesAsync(patient, refs, ct);

        // 訂正された出所の、今の値（医師に見せる補い）。もう一度だけ引く。
        var currents = result.Values.Select(f => f.CurrentRef).OfType<SourceRef>().Where(r => !result.ContainsKey(r)).ToHashSet();
        var values = currents.Count == 0 ? [] : await ReadStatesAsync(patient, currents, ct);
        foreach (var source in refs)
        {
            if (result[source] is { CurrentRef: { } current } facts && (values.GetValueOrDefault(current) ?? result.GetValueOrDefault(current)) is { Copy: { } copy })
            {
                result[source] = facts with { Current = copy };
            }
        }

        return result;
    }

    private async Task<Dictionary<SourceRef, SourceFacts>> ReadStatesAsync(PatientId patient, HashSet<SourceRef> refs, CancellationToken ct)
    {
        var result = new Dictionary<SourceRef, SourceFacts>();
        List<SourceRef> Of(string kind) => refs.Where(r => r.Kind == kind).ToList();

        if (Of(SourceKinds.Preinterview) is { Count: > 0 } measured)
        {
            var ids = measured.SelectMany(r => r.Id2 is { } second ? new[] { r.Id, second } : [r.Id]).Distinct().Select(PreinterviewMeasurementRef.From).ToList();
            var states = await TryReadAsync(() => preinterviews.GetStatesAsync(patient, ids, ct), ct);
            foreach (var r in measured)
            {
                result[r] = states is null ? SourceFacts.Unknown : MeasuredFacts(r, states);
            }
        }

        if (Of(SourceKinds.LabResult) is { Count: > 0 } results)
        {
            var states = await TryReadAsync(() => labs.GetStatesAsync(patient, results.Select(r => LabResultRef.From(r.Id)).ToList(), ct), ct);
            foreach (var r in results)
            {
                result[r] = (states?.GetValueOrDefault(LabResultRef.From(r.Id))) switch
                {
                    QuotedLabValueState.Current c => new SourceFacts(SourceStateCodes.Current, CopyOf(c.Value))
                    {
                        Reviewed = c.Value.ReviewState == LabReviewStates.Reviewed,
                        BlockedRejectionId = c.BlockedRejectionId?.Value,
                        LinkReviewMissing = !c.ReviewedOnLiveLink,
                    },
                    QuotedLabValueState.Superseded s => new SourceFacts(
                        SourceStateCodes.Superseded, CurrentRef: s.CurrentResultId is { } id ? new SourceRef(SourceKinds.LabResult, id.Value, null) : null)
                    {
                        BlockedRejectionId = s.BlockedRejectionId?.Value,
                        LinkReviewMissing = !s.ReviewedOnLiveLink,
                    },

                    // 検査結果の withdrawn は、結び付けの取消だけ（引用メモ 6.5）。別の患者の値だったことを、名前で分ける。取り込めない訂正の知らせは出さない。
                    QuotedLabValueState.Withdrawn w => new SourceFacts(SourceStateCodes.Unlinked) { LastUnlinkedAt = w.LastUnlinkedAt },
                    QuotedLabValueState.NotOfPatient => SourceFacts.NotOfPatient,
                    _ => SourceFacts.Unknown,
                };
            }
        }

        if (Of(SourceKinds.Disease) is { Count: > 0 } diseases)
        {
            var states = await TryReadAsync(() => orders.GetDiseaseStatesAsync(patient, diseases.Select(r => new DiseaseVersionId(r.Id)).ToList(), ct), ct);
            foreach (var r in diseases)
            {
                result[r] = states is null ? SourceFacts.Unknown
                    : states.TryGetValue(new DiseaseVersionId(r.Id), out var s) ? OrderFacts(SourceKinds.Disease, s, v => v.Value) : SourceFacts.NotOfPatient;
            }
        }

        if (Of(SourceKinds.Prescription) is { Count: > 0 } prescriptions)
        {
            var states = await TryReadAsync(() => orders.GetPrescriptionStatesAsync(patient, prescriptions.Select(r => new PrescriptionVersionId(r.Id)).ToList(), ct), ct);
            foreach (var r in prescriptions)
            {
                result[r] = states is null ? SourceFacts.Unknown
                    : states.TryGetValue(new PrescriptionVersionId(r.Id), out var s) ? OrderFacts(SourceKinds.Prescription, s, v => v.Value) : SourceFacts.NotOfPatient;
            }
        }

        return result;
    }

    private static SourceFacts MeasuredFacts(SourceRef source, IReadOnlyDictionary<PreinterviewMeasurementRef, QuotedPreinterviewValueState> states)
    {
        // 血圧の片方でも、その患者の測定値でなければ、組の全体を「その患者の値でない」とする。
        if (!states.TryGetValue(PreinterviewMeasurementRef.From(source.Id), out var high))
        {
            return SourceFacts.NotOfPatient;
        }

        QuotedPreinterviewValueState? low = null;
        if (source.Id2 is { } second && !states.TryGetValue(PreinterviewMeasurementRef.From(second), out low))
        {
            return SourceFacts.NotOfPatient;
        }

        var parts = low is null ? new[] { high } : [high, low];
        var code = parts.Any(p => p.Status == QuotedPreinterviewStatus.Withdrawn) ? SourceStateCodes.Withdrawn
            : parts.Any(p => p.Status == QuotedPreinterviewStatus.Superseded) ? SourceStateCodes.Superseded
            : SourceStateCodes.Current;
        var current = code == SourceStateCodes.Superseded && high.CurrentMeasurementId is { } h && (low is null || low.CurrentMeasurementId is not null)
            ? new SourceRef(SourceKinds.Preinterview, h.Value, low?.CurrentMeasurementId?.Value) : null;
        return new SourceFacts(code, CopyOf(high.Value, low?.Value), current)
        {
            MeasurementItemId = high.Value.ItemId.Value,
            IsHalfOfBloodPressure = low is null && DocumentRules.IsBloodPressurePart(high.Value.StandardKind),
            IsBloodPressurePair = low is not null && high.Value.VersionId == low.Value.VersionId
                && high.Value.StandardKind == StandardMeasurementKind.SystolicBloodPressure && low.Value.StandardKind == StandardMeasurementKind.DiastolicBloodPressure,
        };
    }

    private static SourceFacts OrderFacts<TVersion>(string kind, QuotedOrderState<TVersion> state, Func<TVersion, Guid> id)
        where TVersion : struct => new(
            state.Status switch
            {
                QuotedOrderStatus.Current => SourceStateCodes.Current,
                QuotedOrderStatus.Superseded => SourceStateCodes.Superseded,
                _ => SourceStateCodes.Withdrawn,
            },
            CopyOf(kind, state.Order, id),
            state is { Status: QuotedOrderStatus.Superseded, CurrentVersionId: { } current } ? new SourceRef(kind, id(current), null) : null)
        {
            CurrentVersionNumber = state.CurrentVersionNumber,
            CorrectedSince = state.CorrectedSince,
        };

    public static SourceCopy CopyOf(QuotablePreinterviewValue high, QuotablePreinterviewValue? low) =>
        new(new SourceRef(SourceKinds.Preinterview, high.MeasurementId.Value, low?.MeasurementId.Value))
        {
            PreinterviewVersionId = high.VersionId.Value,
            ItemName = high.ItemName,
            Value = high.Value,
            Value2 = low?.Value,
            Unit = MeasurementCodes.Code(high.Unit),
            MeasuredAt = high.MeasuredAt,
            RecordedBy = high.RecordedBy.Value,
        };

    private static SourceCopy CopyOf(QuotableLabValue v) => new(new SourceRef(SourceKinds.LabResult, v.ResultId.Value, null))
    {
        LabReportId = v.ReportId.Value,
        LabLinkId = v.LinkId.Value,
        LabResultVersion = v.VersionNumber,
        LabSourceId = v.SourceId.Value,
        ItemCode = v.ItemCode,
        ItemName = v.ItemName,
        Value = v.ValueText,
        Unit = v.Unit,
        CollectedOn = v.CollectedOn,
    };

    private static SourceCopy CopyOf<TVersion>(string kind, QuotableOrder<TVersion> order, Func<TVersion, Guid> id)
        where TVersion : struct => new(new SourceRef(kind, id(order.VersionId), null))
        {
            SourceVersionNumber = order.VersionNumber,
            SourceFinalizedAt = order.FinalizedAt,
            Text = order.Text,
            TextSchema = order.TextSchema,
        };

    /// <summary>
    /// 欄ごとの候補（6.3）。日付の新しい順にすべて返し、上限を超えるときは日の境目で切る（途中の日を落とすと、続きを日付で読めないため）。
    /// 検査結果・病名・処方・予診のどれかを読めなければ null（「候補がない」と読ませない）。
    /// </summary>
    public async Task<IReadOnlyList<FieldCandidates>?> CandidatesAsync(PatientId patient, TemplateVersion template, DateOnly? before, CancellationToken ct)
    {
        var fields = template.Fields.Where(f => (FieldKinds.IsValue(f.Kind) && f.Origin != ValueOrigins.Manual) || FieldKinds.IsList(f.Kind)).ToList();
        var needsMeasured = fields.Any(f => f.Kind is FieldKinds.BloodPressure or FieldKinds.MeasurementList || f.Origin == ValueOrigins.Preinterview);
        var needsLab = fields.Any(f => f.Kind == FieldKinds.LabList || f.Origin == ValueOrigins.Lab);
        var measured = needsMeasured ? await TryReadAsync(() => preinterviews.ListCurrentAsync(patient, before, DocumentLimits.MaxCandidateRead, ct), ct) : new([], false);
        var results = needsLab ? await TryReadAsync(() => labs.ListCurrentAsync(patient, null, before, DocumentLimits.MaxCandidateRead, ct), ct) : new([], false);
        var diseases = fields.Any(f => f.Kind == FieldKinds.DiseaseList) ? await TryReadAsync(() => orders.ListCurrentDiseasesAsync(patient, ct), ct) : [];
        var prescriptions = fields.Any(f => f.Kind == FieldKinds.PrescriptionList)
            ? await TryReadAsync(() => orders.ListCurrentPrescriptionsAsync(patient, before, DocumentLimits.MaxCandidates + 1, ct), ct) : new([], false);
        if (measured is null || results is null || diseases is null || prescriptions is null)
        {
            return null;
        }

        // 口が件数で切ったときの、最も古い日（欄に分ける前の、口が返した行の全部で決める。欄ごとに決めると、欄に1件も出ないときに続きへ進めない。22.3 の K6）。
        ReadCut? measuredCut = measured.Truncated ? ReadCut.Of(measured.Values.Select(v => v.MeasuredOn)) : null;
        ReadCut? resultsCut = results.Truncated ? ReadCut.Of(results.Values.Select(v => v.CollectedOn)) : null;
        ReadCut? prescriptionsCut = prescriptions.Truncated ? ReadCut.Of(prescriptions.Orders.Select(p => p.Date)) : null;
        var pairs = measured.Values.Where(v => v.StandardKind == StandardMeasurementKind.SystolicBloodPressure)
            .Join(measured.Values.Where(v => v.StandardKind == StandardMeasurementKind.DiastolicBloodPressure), h => h.VersionId, l => l.VersionId, (h, l) => (High: h, Low: l)).ToList();
        return fields.Select(f =>
        {
            switch (f.Kind)
            {
                case FieldKinds.DiseaseList:
                    // 病名は患者ごとに数えられる件数なので、すべて返す（before も当てない）。
                    return new FieldCandidates(f, diseases.Select(d => new CandidateRow(CopyOf(SourceKinds.Disease, d, v => v.Value), d.Date, null, null, true, null)).ToList(), false, null);
                case FieldKinds.PrescriptionList:
                    return Cut(f, prescriptions.Orders.Select(p => new CandidateRow(CopyOf(SourceKinds.Prescription, p, v => v.Value), p.Date, null, null, true, null)), prescriptionsCut);
                case FieldKinds.BloodPressure:
                    return Cut(f, pairs.Select(p => MeasuredRow(f, p.High, p.Low)), measuredCut);
                case FieldKinds.MeasurementList:
                    // 血圧は上と下の組だけを出す（片方だけの行は、紙で何の値か読み違える。22.3 の K5）。
                    return Cut(f, pairs.Select(p => MeasuredRow(f, p.High, p.Low))
                        .Concat(measured.Values.Where(v => !DocumentRules.IsBloodPressurePart(v.StandardKind)).Select(v => MeasuredRow(f, v, null)))
                        .OrderByDescending(r => r.At).ThenBy(r => r.Copy.Ref.Id), measuredCut);
                case FieldKinds.LabList:
                    return Cut(f, results.Values.Select(v => LabRow(f, v)), resultsCut);
                default:
                    return f.Origin == ValueOrigins.Lab
                        ? Cut(f, results.Values.Where(v => f.LabItems.Contains(new TemplateLabItem(v.SourceId.Value, v.ItemCode))).Select(v => LabRow(f, v)), resultsCut)
                        : Cut(f, measured.Values.Where(v => v.ItemId.Value == f.MeasurementItemId).Select(v => MeasuredRow(f, v, null)), measuredCut);
            }
        }).ToList();
    }

    private static CandidateRow MeasuredRow(TemplateField field, QuotablePreinterviewValue high, QuotablePreinterviewValue? low)
    {
        var copy = CopyOf(high, low);
        var fits = DocumentRules.UnitMatches(field, copy);
        return new CandidateRow(copy, high.MeasuredOn, high.MeasuredAt, null, fits, fits ? null : "unit-mismatch");
    }

    private static CandidateRow LabRow(TemplateField field, QuotableLabValue value)
    {
        var copy = CopyOf(value);
        var reason = value.ReviewState != LabReviewStates.Reviewed ? "unreviewed" : DocumentRules.UnitMatches(field, copy) ? null : "unit-mismatch";
        return new CandidateRow(copy, value.CollectedOn, null, value.SourceName, reason is null, reason);
    }

    /// <summary>
    /// 上限の件数を、日の境目で切る。最初の1日だけで上限を超えるときは、その日をすべて入れる。
    /// 読みの口が件数で切ったときは（<paramref name="read"/>）、途中までかもしれない最も古い日の行を出さず、続きをその日から（翌日より前を）読ませる。欄に1件も残らなくても続きの日を返す。
    /// </summary>
    internal static FieldCandidates Cut(TemplateField field, IEnumerable<CandidateRow> rows, ReadCut? read)
    {
        // 口が返したのが1日のものだけなら、その日を除くと先へ進めない。行を出し、続きの日を返さない（切れたことは返す）。
        var oldest = read is { OnlyDay: false } ? read.Value.Oldest : (DateOnly?)null;
        var kept = new List<CandidateRow>();
        foreach (var day in rows.Where(r => oldest is null || r.Date > oldest).GroupBy(r => r.Date).OrderByDescending(g => g.Key).Select(g => g.ToList()))
        {
            if (kept.Count > 0 && kept.Count + day.Count > DocumentLimits.MaxCandidates)
            {
                return new FieldCandidates(field, kept, true, kept[^1].Date);
            }

            kept.AddRange(day);
        }

        return new FieldCandidates(field, kept, read is not null, oldest?.AddDays(1));
    }
}
