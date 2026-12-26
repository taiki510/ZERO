using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>
/// 引用の出所の今の状態（docs/specs/record-quotations.md 6.5）。予診は <see cref="Measurement"/>、検査結果は <see cref="Lab"/> に出所の値を持つ
/// （検査結果は今の値のときだけ）。<see cref="SourceName"/>・<see cref="LinkNumbers"/> と、本体の3つの項目は検査結果だけ。
/// </summary>
internal sealed record QuotationSourceState(
    string State, Guid? CurrentSourceId = null, bool BlockedCorrection = false, QuotableMeasurement? Measurement = null, QuotableLabValue? Lab = null,
    string? SourceName = null, IReadOnlyDictionary<LabResultLinkRef, int>? LinkNumbers = null)
{
    /// <summary>その報告の、この患者への結び付けを最後に取り消した日時（documents.md 7.4.2 の (a)）。</summary>
    public DateTimeOffset? LastUnlinkedAt { get; init; }

    /// <summary>同じ検体かもしれない別の報告の、この患者への結び付けの取消があるか（同 (b)）。</summary>
    public bool SameSpecimenUnlinkExists { get; init; }

    /// <summary>生きている結び付けで確認した医師がいるか（同 7.4.2）。</summary>
    public bool ReviewedOnLiveLink { get; init; }

    public static readonly QuotationSourceState Unknown = new(QuotationCodes.Unknown);

    public static readonly QuotationSourceState NotOfPatient = new(QuotationCodes.NotOfPatient);
}

/// <summary>下書きの引用の出し入れの決まり（足す出所・その状態・外す行）。</summary>
internal sealed record QuotationChange(
    IReadOnlyList<(int Position, QuotationSource Source, QuotationSourceState State)> Added, IReadOnlyList<RecordDraftQuotationRow> Removed, int LastPosition)
{
    public bool IsEmpty => Added.Count == 0 && Removed.Count == 0;

    public IEnumerable<(int Position, QuotationSource Source, QuotationSourceState State)> InState(params string[] states) => Added.Where(a => states.Contains(a.State.State));
}

/// <summary>
/// O欄への引用の読み書き（docs/specs/record-quotations.md 6節、ADR-0052）。「今の値」は出所を持つ側の決まりで決める（予診は <see cref="PreinterviewStore"/>、
/// 検査結果は <see cref="IQuotableLabValues"/>）。どれも作業の単位のトランザクションの中で動く。患者は呼ぶ側が記録の行から渡す（要求の本文・クエリの患者を渡さない）。
/// </summary>
internal sealed partial class QuotationStore(
    RecordsDbContext db, IUnitOfWork unitOfWork, ITenantContext tenant, PreinterviewStore preinterviews, IQuotableLabValues labValues, IStaffDirectory staffDirectory,
    ILogger<QuotationStore> logger)
{
    private const string LabSavepoint = "quoted_lab";

    [LoggerMessage(Level = LogLevel.Warning, Message = "引用の照らしで検査結果の側を読めませんでした（SQLSTATE {SqlState}）。")]
    private static partial void LogLabUnreadable(ILogger logger, string sqlState);

    /// <summary>その種類の出所を読む操作があるか（7節の冒頭。今の表の操作をそのまま使う）。</summary>
    public Task<bool> CanReadKindAsync(string kind, StaffId staff, CancellationToken ct) => staffDirectory.CanStaffPerformAsync(
        staff, kind == QuotationCodes.LabResult ? Operation.RecordHistoryReadView : Operation.PreinterviewRecordView, ct);

    /// <summary>
    /// 検査結果の側（Orders）の読みを、失敗しても要求のトランザクションを続けられる形で行う（6.5。DB の読みの失敗はトランザクション全体を中断するので、
    /// セーブポイントに戻す）。DB が誤りを返したときだけ null（読めなかった）。接続が切れた失敗・取り消しは、そのまま外へ出す。
    /// </summary>
    private async Task<T?> TryReadLabAsync<T>(Func<Task<T>> read, CancellationToken ct)
        where T : class
    {
        await unitOfWork.BeginAsync(ct);
        await unitOfWork.Transaction.SaveAsync(LabSavepoint, ct);
        try
        {
            var result = await read();
            await unitOfWork.Transaction.ReleaseAsync(LabSavepoint, ct);
            return result;
        }
        catch (PostgresException ex) when (!ct.IsCancellationRequested)
        {
            await unitOfWork.Transaction.RollbackAsync(LabSavepoint, ct);
            LogLabUnreadable(logger, ex.SqlState);
            return null;
        }
    }

    /// <summary>候補の検査結果（患者の今の値）。読めなければ null。</summary>
    public Task<QuotableLabValuePage?> ListLabValuesAsync(PatientId patient, DateOnly? from, DateOnly? before, int limit, CancellationToken ct) =>
        TryReadLabAsync(() => labValues.ListCurrentAsync(patient, from, before, limit, ct), ct);

    /// <summary>候補の予診の測定値（患者の今の値。期間は測った日時の日本の日付。新しい順、同じ予診の中は項目の並び順）。</summary>
    public async Task<(IReadOnlyList<QuotableMeasurement> Items, bool Truncated)> ListMeasurementsAsync(
        PatientId patient, DateOnly? from, DateOnly? before, int limit, CancellationToken ct)
    {
        var all = (await preinterviews.ListQuotableAsync(patient, ct))
            .Where(m => (from is null || RecordStore.ServiceDateOf(m.MeasuredAt) >= from) && (before is null || RecordStore.ServiceDateOf(m.MeasuredAt) < before))
            .OrderByDescending(m => m.MeasuredAt).ThenBy(m => m.VersionId.Value).ThenBy(m => m.DisplayOrder).ThenBy(m => m.MeasurementId)
            .ToList();
        return (all.Take(limit).ToList(), all.Count > limit);
    }

    /// <summary>
    /// 出所ごとの、その患者の値としての今の状態。その患者の値でない出所は not-of-patient、検査結果の側を読めなければ unknown。
    /// </summary>
    public async Task<IReadOnlyDictionary<QuotationSource, QuotationSourceState>> GetStatesAsync(
        PatientId patient, IReadOnlyCollection<QuotationSource> sources, CancellationToken ct)
    {
        var result = new Dictionary<QuotationSource, QuotationSourceState>();
        var measurementIds = sources.Where(s => s.Kind == QuotationCodes.PreinterviewMeasurement).Select(s => s.Id).Distinct().ToList();
        if (measurementIds.Count > 0)
        {
            var states = await preinterviews.GetMeasurementStatesAsync(patient, measurementIds, ct);
            foreach (var id in measurementIds)
            {
                result[new QuotationSource(QuotationCodes.PreinterviewMeasurement, id)] = states.TryGetValue(id, out var state)
                    ? new QuotationSourceState(state.State, state.CurrentMeasurementId, Measurement: state.Measurement)
                    : QuotationSourceState.NotOfPatient;
            }
        }

        var labIds = sources.Where(s => s.Kind == QuotationCodes.LabResult).Select(s => s.Id).Distinct().ToList();
        if (labIds.Count > 0)
        {
            var states = await TryReadLabAsync(() => labValues.GetStatesAsync(patient, labIds.Select(LabResultRef.From).ToList(), ct), ct);
            foreach (var id in labIds)
            {
                // 口が答えなかった ID は「分からない」（今の値と読ませない）。
                var state = states is not null && states.TryGetValue(LabResultRef.From(id), out var s) ? s : null;
                result[new QuotationSource(QuotationCodes.LabResult, id)] = state switch
                {
                    QuotedLabValueState.Current c => OfPatient(QuotationCodes.Current, c) with { Lab = c.Value },
                    QuotedLabValueState.Superseded p => OfPatient(QuotationCodes.Superseded, p) with { CurrentSourceId = p.CurrentResultId?.Value },
                    QuotedLabValueState.Withdrawn w => OfPatient(QuotationCodes.Withdrawn, w),
                    QuotedLabValueState.NotOfPatient => QuotationSourceState.NotOfPatient,
                    _ => QuotationSourceState.Unknown,
                };
            }
        }

        return result;

        static QuotationSourceState OfPatient(string code, QuotedLabValueState.OfPatient s) =>
            new(code, BlockedCorrection: s.BlockedCorrection, SourceName: s.SourceName, LinkNumbers: s.LinkNumbers)
            {
                LastUnlinkedAt = s.LastUnlinkedAt, SameSpecimenUnlinkExists = s.SameSpecimenUnlinkExists, ReviewedOnLiveLink = s.ReviewedOnLiveLink,
            };
    }

    /// <summary>下書きの試みの引用の行（外した行を含む。位置の順）。</summary>
    private Task<List<RecordDraftQuotationRow>> AllOfDraftAsync(RecordDraftRow draft, CancellationToken ct) =>
        db.DraftQuotations.AsNoTracking()
            .Where(q => q.RecordId == draft.RecordId && q.VersionNumber == draft.VersionNumber && q.AttemptNumber == draft.AttemptNumber)
            .OrderBy(q => q.Position).ToListAsync(ct);

    /// <summary>下書きの、外していない引用（位置の順）。</summary>
    public async Task<IReadOnlyList<RecordDraftQuotationRow>> LiveOfDraftAsync(RecordDraftRow draft, CancellationToken ct) =>
        (await AllOfDraftAsync(draft, ct)).Where(q => q.RemovedRevision is null).ToList();

    /// <summary>
    /// 送られた引用の一覧（外していない引用の全部）と今の下書きを比べ、足す出所と外す行を決め、足す出所の今の状態を引く（6.2 の2・3）。何も書かない。
    /// 状態を引く患者は記録の患者。
    /// </summary>
    public async Task<QuotationChange> CompareAsync(ClinicalRecordRow record, RecordDraftRow draft, IReadOnlyList<QuotationSource> wanted, CancellationToken ct)
    {
        var all = await AllOfDraftAsync(draft, ct);
        var live = all.Where(q => q.RemovedRevision is null).ToList();
        var known = live.Select(q => q.Source).ToHashSet();
        var added = wanted.Select((source, index) => (Position: index + 1, Source: source)).Where(x => !known.Contains(x.Source)).ToList();
        var states = await GetStatesAsync(record.PatientId, added.Select(a => a.Source).ToList(), ct);
        return new QuotationChange(
            added.Select(a => (a.Position, a.Source, states[a.Source])).ToList(), live.Where(q => !wanted.Contains(q.Source)).ToList(),
            all.Count == 0 ? 0 : all.Max(q => q.Position));
    }

    /// <summary>
    /// 引用の出し入れを書く（6.2 の6）。写しは引いた出所の値から作る。<paramref name="revision"/> は、この保存の後の下書きの revision。
    /// 呼ぶ側が、足す出所がすべて今の値であることを確かめた後に呼ぶ。
    /// </summary>
    public async Task ApplyAsync(ClinicalRecordRow record, RecordDraftRow draft, QuotationChange change, int revision, DateTimeOffset now, StaffId staff, CancellationToken ct)
    {
        if (change.Removed.Count > 0)
        {
            var tenantId = tenant.Required.Value;
            var ids = change.Removed.Select(q => q.Id.Value).ToArray();
            var updated = await db.Database.ExecuteSqlAsync($"""
                UPDATE records.record_draft_quotation SET removed_revision = {revision}
                WHERE tenant_id = {tenantId} AND id = ANY ({ids}) AND removed_revision IS NULL
                """, ct);
            if (updated != ids.Length)
            {
                throw new InvalidOperationException("引用を外せませんでした（ロックの下で起きないはずの食い違い）。");
            }
        }

        var position = change.LastPosition;
        foreach (var (_, source, state) in change.Added)
        {
            var row = Snapshot(source, state);
            row.Id = QuotationId.New();
            row.RecordId = record.Id;
            row.PatientId = record.PatientId;
            row.VersionNumber = draft.VersionNumber;
            row.AttemptNumber = draft.AttemptNumber;
            row.Position = (short)++position;
            row.QuotedAt = now;
            row.QuotedBy = staff;
            row.AddedRevision = revision;
            db.DraftQuotations.Add(row);
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>出所の今の値からの写し。今の値でなければ作らない（実装の誤りで古い値・別の患者の値を写さない）。</summary>
    private static RecordDraftQuotationRow Snapshot(QuotationSource source, QuotationSourceState state) => state switch
    {
        { State: QuotationCodes.Current, Measurement: { } m } when source == new QuotationSource(QuotationCodes.PreinterviewMeasurement, m.MeasurementId) =>
            new RecordDraftQuotationRow
            {
                SourceKind = source.Kind,
                SourceId = source.Id,
                PreinterviewVersionId = m.VersionId,
                ItemName = m.ItemName,
                ValueText = m.Value,
                Unit = MeasurementCodes.Code(m.Unit),
                MeasuredAt = m.MeasuredAt,
                RecordedBy = m.RecordedBy,
            },
        { State: QuotationCodes.Current, Lab: { } v } when source == new QuotationSource(QuotationCodes.LabResult, v.ResultId.Value) =>
            new RecordDraftQuotationRow
            {
                SourceKind = source.Kind,
                SourceId = source.Id,
                LabReportId = v.ReportId,
                LabLinkId = v.LinkId,
                LabResultVersion = v.VersionNumber,
                ItemName = v.ItemName,
                ValueText = v.ValueText,
                Unit = v.Unit,
                CollectedOn = v.CollectedOn,
            },
        _ => throw new InvalidOperationException("今の値でない出所の写しは作れません。"),
    };

    /// <summary>確定する版の引用を書く（6.3 の4）。版の行より先に呼ぶ（版の行が先にあると DB が拒む。5.1）。</summary>
    public async Task WriteVersionAsync(IReadOnlyList<RecordDraftQuotationRow> live, RecordVersionId version, CancellationToken ct)
    {
        if (live.Count > 0)
        {
            db.VersionQuotations.AddRange(live.Select(q => q.ToVersion(version)));
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>元の版の引用を、訂正の下書きに写す（6.4。引用した時刻・職員は元のまま、ID は新しい）。下書きの行を書いた後に呼ぶ。</summary>
    public async Task CopyToCorrectionAsync(RecordVersionId from, int versionNumber, short attemptNumber, CancellationToken ct)
    {
        var rows = await db.VersionQuotations.AsNoTracking().Where(q => q.VersionId == from).OrderBy(q => q.Position).ToListAsync(ct);
        if (rows.Count > 0)
        {
            db.DraftQuotations.AddRange(rows.Select(q => q.ToCorrectionDraft(versionNumber, attemptNumber)));
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// 患者の記録の版・下書きの引用を、状態と合わせて読む（6.5 の表のすべての読みがこれを通る）。閲覧の記録を積んだ後に呼ぶ。
    /// </summary>
    public async Task<QuotationView> ViewAsync(
        PatientId patient, IReadOnlyCollection<RecordVersionId> versions, IReadOnlyCollection<RecordDraftRow> drafts, CancellationToken ct)
    {
        var versionIds = versions.Distinct().ToList();
        var ofVersions = versionIds.Count == 0
            ? []
            : await db.VersionQuotations.AsNoTracking().Where(q => q.PatientId == patient && versionIds.Contains(q.VersionId)).OrderBy(q => q.Position).ToListAsync(ct);
        var recordIds = drafts.Select(d => d.RecordId).Distinct().ToList();
        var ofDrafts = recordIds.Count == 0
            ? []
            : (await db.DraftQuotations.AsNoTracking().Where(q => q.PatientId == patient && recordIds.Contains(q.RecordId) && q.RemovedRevision == null)
                .OrderBy(q => q.Position).ToListAsync(ct))
                .Where(q => drafts.Any(d => d.RecordId == q.RecordId && d.VersionNumber == q.VersionNumber && d.AttemptNumber == q.AttemptNumber)).ToList();
        var states = await GetStatesAsync(patient, ofVersions.Select(q => q.Source).Concat(ofDrafts.Select(q => q.Source)).Distinct().ToList(), ct);
        return new QuotationView(ofVersions, ofDrafts, states);
    }
}

/// <summary>読むときの引用と状態（7.3）。値の写しは行のまま、状態だけを今の出所から決める。</summary>
internal sealed class QuotationView(
    IReadOnlyList<RecordVersionQuotationRow> ofVersions, IReadOnlyList<RecordDraftQuotationRow> ofDrafts,
    IReadOnlyDictionary<QuotationSource, QuotationSourceState> states)
{
    /// <summary>引用の行に出る職員（予診を記録した職員）。名前を引くために呼ぶ側の一覧へ足す。</summary>
    public IEnumerable<StaffId> Staff => ofVersions.Cast<QuotationRow>().Concat(ofDrafts).Where(q => q.RecordedBy is not null).Select(q => q.RecordedBy!.Value);

    /// <param name="forPrint">刷る前の窓の材料（同じ検体かもしれない別の報告の取消。documents.md 7.4.2）を足すか。版を刷れる職員（医師）の、1つの版の読みだけ。</param>
    public IReadOnlyList<object> OfVersion(RecordVersionId version, EncounterId? encounter, Func<StaffId, object> names, bool forPrint = false) =>
        ofVersions.Where(q => q.VersionId == version).Select(q =>
        {
            var json = Json(q, encounter, names);
            if (forPrint && q.SourceKind == QuotationCodes.LabResult)
            {
                json["sameSpecimenUnlinkExists"] = StateOf(q).SameSpecimenUnlinkExists;
            }

            return (object)json;
        }).ToList();

    /// <summary>版の引用と今の状態（紙に刷る順）。</summary>
    public IReadOnlyList<PrintedQuotation> PrintedOf(RecordVersionId version) =>
        ofVersions.Where(q => q.VersionId == version).Select(q => new PrintedQuotation(q, StateOf(q))).ToList();

    public IReadOnlyList<object> OfDraft(RecordDraftRow draft, EncounterId? encounter, Func<StaffId, object> names) =>
        OfDraftRows(draft).Select(q => Json(q, encounter, names)).ToList();

    /// <summary>時系列の行に出す件数と、今の値と確かめられない引用があるか（値は出さない。6.5）。</summary>
    public (int Count, bool SourceChanged) SummaryOfVersion(RecordVersionId version) => Summary(ofVersions.Where(q => q.VersionId == version));

    public (int Count, bool SourceChanged) SummaryOfDraft(RecordDraftRow draft) => Summary(OfDraftRows(draft));

    private IEnumerable<RecordDraftQuotationRow> OfDraftRows(RecordDraftRow draft) =>
        ofDrafts.Where(q => q.RecordId == draft.RecordId && q.VersionNumber == draft.VersionNumber && q.AttemptNumber == draft.AttemptNumber);

    private (int Count, bool SourceChanged) Summary(IEnumerable<QuotationRow> rows)
    {
        var list = rows.ToList();
        // 件数は画面の並びの行の数にそろえる：同じ予診の版の血圧の上と下は、1行・1件（14.2）。片方だけ状態が違うときは2行・2件。
        var pairs = list.Where(q => StandardKindOf(q) == MeasurementCodes.Code(StandardMeasurementKind.DiastolicBloodPressure))
            .Count(low => list.Any(high => StandardKindOf(high) == MeasurementCodes.Code(StandardMeasurementKind.SystolicBloodPressure)
                && high.PreinterviewVersionId == low.PreinterviewVersionId && StateOf(high).State == StateOf(low).State));
        return (list.Count - pairs, list.Any(q => StateOf(q).State != QuotationCodes.Current));
    }

    private string? StandardKindOf(QuotationRow row) => StateOf(row).Measurement?.StandardKind;

    /// <summary>出所の状態。確定した後に「その患者の値でない」と読めたら（DB の守りがあるので起きないはず）、今の値と言わず unknown にする。</summary>
    private QuotationSourceState StateOf(QuotationRow row) =>
        states.TryGetValue(row.Source, out var state) && state.State != QuotationCodes.NotOfPatient ? state : QuotationSourceState.Unknown;

    private Dictionary<string, object?> Json(QuotationRow q, EncounterId? encounter, Func<StaffId, object> names)
    {
        var state = StateOf(q);
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["quotationId"] = q.Id.Value,
            ["section"] = q.Section,
            ["position"] = (int)q.Position,
            ["sourceKind"] = q.SourceKind,
            ["sourceId"] = q.SourceId,
            ["itemName"] = q.ItemName,
            ["value"] = q.ValueText,
            ["unit"] = q.Unit,
            ["measuredAt"] = q.MeasuredAt,
            ["collectedOn"] = q.CollectedOn,
            ["recordedBy"] = q.RecordedBy is { } by ? names(by) : null,
            ["sourceName"] = state.SourceName,
            ["reportId"] = q.LabReportId?.Value,
            ["linkNo"] = q.LabLinkId is { } link && state.LinkNumbers is { } numbers && numbers.TryGetValue(link, out var no) ? no : null,
            ["preinterviewId"] = state.Measurement?.PreinterviewId.Value,
            ["preinterviewVersionId"] = q.PreinterviewVersionId?.Value,
            ["preinterviewEncounterId"] = state.Measurement?.EncounterId.Value, // ［元の記録を開く］で予診の版の履歴を読むのに要る受付（14.7）
            ["standardKind"] = state.Measurement?.StandardKind,
            ["sameEncounter"] = state.Measurement is { } m ? m.EncounterId == encounter : null,
            ["quotedAt"] = q.QuotedAt,
            ["sourceState"] = state.State,
            ["blockedCorrection"] = state.BlockedCorrection,
            ["currentSourceId"] = state.CurrentSourceId,
        };
    }
}
