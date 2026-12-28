using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Orders;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.BillingLink;

/// <summary>受付の送信の1行と、その最後の試行（docs/specs/billing-link-m3.md 12節の判定に使う）。</summary>
internal sealed record SnapSubmission(
    Guid Id, string Kind, int Generation, int? RecordChangeCount, DateTimeOffset RequestedAt, Guid? TargetId, Guid IdempotencyKey,
    string? LastMode, string? LastOutcome, DateTimeOffset? LastStartedAt, bool EverCancelled, IReadOnlyList<Guid> DrugVersions)
{
    /// <summary>送った病名の版の集まり（submission_disease_item。BL-4b。12.3 の病名の写し）。</summary>
    public IReadOnlyList<Guid> DiseaseVersions { get; init; } = [];

    /// <summary>
    /// 送った検査の明細の指示の版の集まり（submission_lab_item。billing-medical-data.md 12.7）。件数 lab_item_count が NULL の行（#543 より前の送信・来院の送信）は null で、
    /// 検査の部分を比べない。
    /// </summary>
    public IReadOnlyList<Guid>? LabVersions { get; init; }

    /// <summary>送った栄養指導の明細の記録の版の集まり（submission_nutrition_item。12.7）。件数 nutrition_item_count が NULL の行は null で、栄養指導の部分を比べない。</summary>
    public IReadOnlyList<Guid>? NutritionVersions { get; init; }

    /// <summary>送った栄養指導の明細の記録の集まり（「送り直すものなし」の判定。12.8）。</summary>
    public IReadOnlyList<Guid> NutritionRecords { get; init; } = [];
}

/// <summary>「レセコンで直した」の記録（12.5）。</summary>
internal sealed record SnapResolution(Guid Id, string Kind, Guid? SubmissionId, long Seq, int? RecordChangeCount, IReadOnlyList<Guid>? PrescriptionVersions, Guid IdempotencyKey)
{
    /// <summary>記録の時点の病名の版の集まり（BL-4b より前の記録は null。そのときは送った明細の写しと比べる）。</summary>
    public IReadOnlyList<Guid>? DiseaseVersions { get; init; }

    /// <summary>記録の時点の当日の検査の指示の版の集まり（#543 より前の記録は null。billing-medical-data.md 12.7 の3）。</summary>
    public IReadOnlyList<Guid>? LabOrderVersions { get; init; }

    /// <summary>記録の時点の栄養指導の記録の版の集まり（#543 より前の記録は null。12.7 の3）。</summary>
    public IReadOnlyList<Guid>? NutritionRecordVersions { get; init; }
}

/// <summary>
/// 受付ごとの台帳の写し（読むだけ。ロックを取らない）。印（12.3）、受付の取消の答え（12.6）、削除・取消の状態（12.4・12.6）をここで決める。
/// 受付一覧・画面B・各操作の確かめが同じ決め方を使う（食い違わない）。
/// </summary>
internal sealed class EncounterLedger
{
    public required EncounterId Encounter { get; init; }

    public required IReadOnlyList<SnapSubmission> Submissions { get; init; }

    public required string? LinkOwner { get; init; }

    public required Guid? LinkId { get; init; }

    public required IReadOnlyList<SnapResolution> Resolutions { get; init; }

    public required DateTimeOffset Now { get; init; }

    public required TimeSpan Deadline { get; init; }

    public SnapSubmission? Visit => Submissions.FirstOrDefault(s => s.Kind == SubmissionKinds.VisitRegistration && s.Generation == 1);

    public IEnumerable<SnapSubmission> MedicalDataGenerations => Submissions.Where(s => s.Kind == SubmissionKinds.MedicalData).OrderBy(s => s.Generation);

    /// <summary>中途データの最大の世代（なければ null）。</summary>
    public SnapSubmission? LatestMedicalData => MedicalDataGenerations.LastOrDefault();

    public SnapSubmission? Cancellation => Submissions.FirstOrDefault(s => s.Kind == SubmissionKinds.VisitCancellation);

    public SnapSubmission? DeletionOf(Guid medicalData) => Submissions.FirstOrDefault(s => s.Kind == SubmissionKinds.MedicalDataDeletion && s.TargetId == medicalData);

    /// <summary>最後の試行の状態：none（試行なし）・sending（結果なし・期限の中）・unknown（結果なし・期限の後か unknown）・結果の符号。</summary>
    public string StateOf(SnapSubmission submission)
    {
        if (submission.LastMode is null)
        {
            return "none";
        }

        if (submission.LastOutcome is null)
        {
            return submission.LastStartedAt is { } started && Now < started + Deadline ? "sending" : Outcomes.Unknown;
        }

        return submission.LastOutcome;
    }

    /// <summary>来院の送信 V がレセコンに中身がある・ありうる（12.3 の1）。receipt_system には V がないので、結び付けがあることで読む（推測 (8)）。</summary>
    public bool VisitPresentAtReceipt => Visit is { } v
        ? StateOf(v) is Outcomes.Accepted or Outcomes.AcceptedWithWarning or Outcomes.Found or Outcomes.Unknown or "sending"
        : LinkOwner == Owners.ReceiptSystem;

    /// <summary>zero のレセコンの受付の取消の結果に cancelled があった（レセコンの受付はない）。</summary>
    public bool ReceiptVisitCancelled => Cancellation?.EverCancelled == true;

    /// <summary>中途データの送信がレセコンに中身がある・ありうる状態か。</summary>
    public bool MedicalDataPresent(SnapSubmission md) =>
        StateOf(md) is Outcomes.Accepted or Outcomes.AcceptedWithWarning or Outcomes.Found or Outcomes.Partial or Outcomes.Unknown or "sending";

    /// <summary>削除の状態（12.4）。削除がなければ null。</summary>
    public string? DeletionStatus(SnapSubmission md) => DeletionOf(md.Id) is { } d ? StatusOfFollowUp(d, "deleting") : null;

    /// <summary>取消の送信の状態（12.6）。なければ null。</summary>
    public string? CancellationStatus => Cancellation is { } c ? StatusOfFollowUp(c, "cancelling") : null;

    /// <summary>レセコンの受付の取消の結果を待っているか、結果が分からない（中途データの送信・送り直しを止める。12.13 の8）。</summary>
    public bool CancellationUnsettled => CancellationStatus is "cancelling" or Outcomes.Unknown;

    private string StatusOfFollowUp(SnapSubmission submission, string inFlight) => StateOf(submission) switch
    {
        "sending" or "none" => inFlight,
        var state => state,
    };

    /// <summary>レセコンに ZERO の中途データがある・ありうる（最大の世代で、削除が deleted でない。12.6 の MedicalDataLive）。</summary>
    public bool MedicalDataLive => LatestMedicalData is { } md && MedicalDataPresent(md) && DeletionStatus(md) != Outcomes.Deleted;

    /// <summary>記録の基準の送信 R（12.3 の2）：中途データがあればその最大の世代（状態を問わない）、なければ来院の送信。</summary>
    public SnapSubmission? RecordBasis => LatestMedicalData ?? Visit;

    /// <summary>処方・病名の基準 M（12.3 の1）。</summary>
    public SnapSubmission? PrescriptionBasis => LatestMedicalData is { } md && MedicalDataPresent(md) && DeletionStatus(md) != Outcomes.Deleted ? md : null;

    /// <summary>
    /// 「送り直すものなし」の削除の条件（docs/specs/diseases.md 15.7 の3。prescriptions.md 15.8 の3〜5 を置き換える。#488、#540、#470。ADR-0048 の決定4）。
    /// ZERO に今の処方がなく、その受付の病名（ListAsync。取消を除く）がなく、削除する世代の送った明細（処方と病名の合計）が1件以上あり、
    /// 送った処方の明細の版がすべて Orders の答える「取消した処方の版」で、送った病名の明細の版がすべて「取消した病名の版」である。
    /// 明細の版が Orders に見えない取り込み先（処方・病名が書き出しの範囲の外）は当たらない（#433 の守り。tenant-export.md 14.2 の (b)）。
    /// 削除の確かめ・削除の後の resendRequired・「レセコンで直した」の確かめが、この1つの判定を使う（食い違わない）。
    /// </summary>
    /// <param name="diseaseCancellations">その受付の取消した病名の版（IEncounterDiseasesForBilling.CancellationsAsync）。null は取消なし（#540 の単体の試験の形）。</param>
    /// <param name="labs">その受付の当日の検査の指示の版の集まり（billing-medical-data.md 12.8。null は当日の指示なし）。</param>
    /// <param name="nutrition">その受付の栄養指導の記録の版の集まり（12.8。null は記録なし）。</param>
    public static bool NothingToResend(
        SnapSubmission medicalData, EncounterPrescriptionFacts prescriptions, int currentDiseaseCount, EncounterDiseaseCancellations? diseaseCancellations = null,
        EncounterLabOrderFacts? labs = null, EncounterNutritionRecordFacts? nutrition = null)
    {
        ArgumentNullException.ThrowIfNull(medicalData);
        ArgumentNullException.ThrowIfNull(prescriptions);
        labs ??= EncounterLabOrderFacts.None;
        nutrition ??= EncounterNutritionRecordFacts.None;
        var cancelled = prescriptions.CancelledVersions.Select(v => v.Value).ToHashSet();
        var cancelledDiseases = (diseaseCancellations?.CancelledVersions ?? new HashSet<DiseaseVersionId>()).Select(v => v.Value).ToHashSet();
        var cancelledLabs = labs.CancelledSameDayVersions.Select(v => v.Value).ToHashSet();
        var voidedRecords = nutrition.VoidedRecords.Select(r => r.Value).ToHashSet();
        var sentLabs = medicalData.LabVersions ?? [];
        return prescriptions.CurrentVersions.Count == 0 && currentDiseaseCount == 0 && labs.CurrentSameDayVersions.Count == 0 && nutrition.CurrentVersions.Count == 0
            && medicalData.DrugVersions.Count + medicalData.DiseaseVersions.Count + sentLabs.Count + medicalData.NutritionRecords.Count > 0
            && medicalData.DrugVersions.All(cancelled.Contains) && medicalData.DiseaseVersions.All(cancelledDiseases.Contains)
            && sentLabs.All(cancelledLabs.Contains) && medicalData.NutritionRecords.All(voidedRecords.Contains);
    }

    /// <summary>
    /// 送った後に取消した病名の版の数（diseases.md 15.7 の4。中途データの状態の cancelledDiseaseCount）。最大の世代の、印の比べに使う送った病名の版の集まり
    /// （その世代に「レセコンで直した」の記録があればその写し、なければ世代の明細）のうち、取消した病名の版の数。中途データがなければ null。
    /// </summary>
    public int? CancelledDiseaseCount(EncounterDiseaseCancellations diseaseCancellations)
    {
        ArgumentNullException.ThrowIfNull(diseaseCancellations);
        if (LatestMedicalData is not { } md)
        {
            return null;
        }

        var sent = (LatestResolutionOn(md.Id)?.DiseaseVersions ?? md.DiseaseVersions).ToHashSet();
        return diseaseCancellations.CancelledVersions.Count(v => sent.Contains(v.Value));
    }

    /// <summary>R に当てた最後の「レセコンで直した」（seq が最大。12.5）。</summary>
    public SnapResolution? LatestResolutionOn(Guid submission) =>
        Resolutions.Where(r => r.Kind == ManualResolutionKinds.FixedAtReceipt && r.SubmissionId == submission).MaxBy(r => r.Seq);

    /// <summary>
    /// 送った後に変わった印（12.3）。<paramref name="status"/> は受付の状態（取消の受付には出さない）。
    /// <paramref name="diseaseVersions"/> は、その受付で確定した病名の版の集まり（IEncounterDiseasesForBilling.ListAsync。IsCurrent は比べない。12.8）。
    /// 処方・病名の基準 M がなければ読まなくてよい（<see cref="PrescriptionBasis"/> が null なら null を渡せる）。
    /// <paramref name="lastDiseaseCancelledAt"/> は、その受付で確定した版の病名の取消の時刻の最大（IEncounterDiseasesForBilling.CancellationsAsync。
    /// diseases.md 15.7 の1。lastChangedAt の候補に足すだけで、印の判定には使わない）。
    /// </summary>
    /// <param name="labs">その受付の当日の検査の指示の版の集まり（IEncounterLabOrdersForBilling.GetFactsManyAsync。billing-medical-data.md 12.7）。</param>
    /// <param name="nutrition">その受付の栄養指導の記録の版の集まり（INutritionRecordFacts.GetEncounterFactsManyAsync。12.7）。</param>
    public BillingChangedAfterSubmission? ChangedAfterSubmission(
        EncounterStatus status, EncounterRecordFacts records, EncounterPrescriptionFacts prescriptions, IReadOnlyCollection<Guid>? diseaseVersions,
        EncounterLabOrderFacts labs, EncounterNutritionRecordFacts nutrition, DateTimeOffset? lastDiseaseCancelledAt = null)
    {
        ArgumentNullException.ThrowIfNull(labs);
        ArgumentNullException.ThrowIfNull(nutrition);
        if (status == EncounterStatus.Cancelled || !VisitPresentAtReceipt || ReceiptVisitCancelled || RecordBasis is not { } basis)
        {
            return null;
        }

        var resolution = LatestResolutionOn(basis.Id);
        var parts = new List<string>();
        if ((resolution?.RecordChangeCount ?? basis.RecordChangeCount) is int count)
        {
            if (records.ChangeCount != count)
            {
                parts.Add("records");
            }
        }
        else if (records.LastChangedAt is { } changed && changed > basis.RequestedAt)
        {
            parts.Add("records"); // BL-5 より前の行（写しがない。架空のデータだけ）は当初の案の時刻で比べる
        }

        if (PrescriptionBasis is { } md)
        {
            var sent = (resolution?.PrescriptionVersions ?? md.DrugVersions).ToHashSet();
            if (!sent.SetEquals(prescriptions.CurrentVersions.Select(v => v.Value)))
            {
                parts.Add("prescriptions");
            }

            var sentDiseases = (resolution?.DiseaseVersions ?? md.DiseaseVersions).ToHashSet();
            if (!sentDiseases.SetEquals(diseaseVersions ?? throw new InvalidOperationException("病名の版の集まりを読まずに印を決めようとしました。")))
            {
                parts.Add("diseases");
            }

            // 検査・栄養指導（12.7）：比べる相手は (i) 最後の「直した」の写しが非NULL ならその写し、(ii) でなければ M の件数が非NULL なら M の明細、
            // (iii) どちらでもなければ比べない。版の ID の集まりだけを比べ、時刻は比べない（12.7 の6）。
            if ((resolution?.LabOrderVersions ?? md.LabVersions) is { } sentLabs
                && !sentLabs.ToHashSet().SetEquals(labs.CurrentSameDayVersions.Select(v => v.Value)))
            {
                parts.Add("lab_orders");
            }

            if ((resolution?.NutritionRecordVersions ?? md.NutritionVersions) is { } sentNutrition
                && !sentNutrition.ToHashSet().SetEquals(nutrition.CurrentVersions.Select(v => v.Value)))
            {
                parts.Add("nutrition");
            }
        }

        if (parts.Count == 0)
        {
            return null;
        }

        var last = new[]
        {
            records.LastChangedAt, prescriptions.LastFinalizedAt, prescriptions.LastCancelledAt, lastDiseaseCancelledAt, labs.LastChangedAt, nutrition.LastChangedAt,
        }.Max();
        return new BillingChangedAfterSubmission(parts, last);
    }

    /// <summary>受付の取消の答え（12.6 の表。先のものを返す）。</summary>
    public EncounterReceiptCancellationAnswer CancellationAnswer()
    {
        var visitState = Visit is { } v ? StateOf(v) : null;
        var cancellationState = Cancellation is { } c ? StateOf(c) : null;
        if (visitState is Outcomes.Unknown or "sending" || cancellationState is Outcomes.Unknown or "sending")
        {
            return EncounterReceiptCancellationAnswer.Unsettled;
        }

        if (MedicalDataLive)
        {
            return EncounterReceiptCancellationAnswer.MedicalDataLive;
        }

        if (LinkOwner == Owners.Zero && !ReceiptVisitCancelled)
        {
            return EncounterReceiptCancellationAnswer.ZeroOwnedLive;
        }

        if (LinkOwner is null && visitState == Outcomes.FoundDifferent)
        {
            return EncounterReceiptCancellationAnswer.ReceiptVisitConflict;
        }

        return LinkOwner == Owners.ReceiptSystem ? EncounterReceiptCancellationAnswer.ReceiptSystemOwned : EncounterReceiptCancellationAnswer.None;
    }

    /// <summary>
    /// レセコンの側の受付の取消の示し。取消の受付で、レセコンの側で受付の取消が要る（receipt_system の結び付けがあり、「レセコンで取り消した」の記録がない）なら
    /// "at_receipt_required"。ZERO が送った取消が cancelled なのに ZERO の受付が取消でない（12.6 の最後の形）なら "cancelled_at_receipt"。
    /// </summary>
    public string? ReceiptVisitCancellationNotice(EncounterStatus status)
    {
        if (status == EncounterStatus.Cancelled)
        {
            return LinkOwner == Owners.ReceiptSystem && !Resolutions.Any(r => r.Kind == ManualResolutionKinds.ReceiptVisitCancelledAtReceipt)
                ? "at_receipt_required"
                : null;
        }

        return ReceiptVisitCancelled ? "cancelled_at_receipt" : null;
    }
}

/// <summary>「レセコンで直した」の種類（12.5）。</summary>
internal static class ManualResolutionKinds
{
    public const string FixedAtReceipt = "fixed_at_receipt";
    public const string ReceiptVisitCancelledAtReceipt = "receipt_visit_cancelled_at_receipt";
}

/// <summary>受付の集まりの台帳の写しを読む（1回の照会ずつ。受付ごとに往復しない）。作業の単位のトランザクションの中で呼ぶ。</summary>
internal sealed class EncounterLedgerReader(IUnitOfWork unitOfWork, ITenantContext tenant, BillingLinkOptions options)
{
    private async Task<NpgsqlCommand> CommandAsync(string sql, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        // CA2100 抑制の理由：sql はこのクラスの定数だけ。値はパラメータで渡す。
#pragma warning disable CA2100
        var command = new NpgsqlCommand(sql, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
#pragma warning restore CA2100
        command.Parameters.AddWithValue("t", tenant.Required.Value);
        return command;
    }

    public async Task<EncounterLedger> ReadAsync(EncounterId encounter, CancellationToken ct) => (await ReadAsync([encounter], ct))[encounter];

    public async Task<IReadOnlyDictionary<EncounterId, EncounterLedger>> ReadAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken ct)
    {
        var ids = encounters.Distinct().Select(e => e.Value).ToArray();
        var submissions = new List<(Guid Encounter, SnapSubmission Row)>();
        DateTimeOffset now;
        await using (var command = await CommandAsync("""
            SELECT s.encounter_id, s.id, s.kind, s.generation, s.record_change_count, s.requested_at, s.target_submission_id, s.idempotency_key,
                   a.mode, r.outcome, a.started_at,
                   EXISTS (SELECT 1 FROM billing_link.submission_attempt aa JOIN billing_link.submission_attempt_result rr ON rr.tenant_id = aa.tenant_id AND rr.attempt_id = aa.id
                           WHERE aa.tenant_id = @t AND aa.submission_id = s.id AND rr.outcome = 'cancelled'),
                   (SELECT coalesce(array_agg(DISTINCT i.prescription_version_id), '{}') FROM billing_link.submission_drug_item i WHERE i.tenant_id = @t AND i.submission_id = s.id),
                   now(),
                   (SELECT coalesce(array_agg(DISTINCT d.disease_version_id), '{}') FROM billing_link.submission_disease_item d WHERE d.tenant_id = @t AND d.submission_id = s.id),
                   CASE WHEN s.lab_item_count IS NULL THEN NULL ELSE
                     (SELECT coalesce(array_agg(DISTINCT l.lab_order_version_id), '{}') FROM billing_link.submission_lab_item l WHERE l.tenant_id = @t AND l.submission_id = s.id) END,
                   CASE WHEN s.nutrition_item_count IS NULL THEN NULL ELSE
                     (SELECT coalesce(array_agg(DISTINCT n.record_version_id), '{}') FROM billing_link.submission_nutrition_item n WHERE n.tenant_id = @t AND n.submission_id = s.id) END,
                   (SELECT coalesce(array_agg(DISTINCT n.record_id), '{}') FROM billing_link.submission_nutrition_item n WHERE n.tenant_id = @t AND n.submission_id = s.id)
            FROM billing_link.submission s
            LEFT JOIN LATERAL (SELECT a.id, a.mode, a.started_at FROM billing_link.submission_attempt a
                               WHERE a.tenant_id = @t AND a.submission_id = s.id ORDER BY a.attempt_number DESC LIMIT 1) a ON true
            LEFT JOIN billing_link.submission_attempt_result r ON r.tenant_id = @t AND r.attempt_id = a.id
            WHERE s.tenant_id = @t AND s.encounter_id = ANY(@e)
            UNION ALL
            SELECT NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, false, NULL, now(), NULL, NULL, NULL, NULL
            """, ct))
        {
            command.Parameters.AddWithValue("e", ids);
            await using var reader = await command.ExecuteReaderAsync(ct);
            now = default;
            while (await reader.ReadAsync(ct))
            {
                now = reader.GetFieldValue<DateTimeOffset>(13);
                if (reader.IsDBNull(0))
                {
                    continue;
                }

                submissions.Add((reader.GetGuid(0), new SnapSubmission(
                    reader.GetGuid(1), reader.GetString(2), reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetInt32(4), reader.GetFieldValue<DateTimeOffset>(5),
                    reader.IsDBNull(6) ? null : reader.GetGuid(6), reader.GetGuid(7), reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetString(9), reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10), reader.GetBoolean(11),
                    reader.GetFieldValue<Guid[]>(12))
                {
                    DiseaseVersions = reader.GetFieldValue<Guid[]>(14),
                    LabVersions = reader.IsDBNull(15) ? null : reader.GetFieldValue<Guid[]>(15),
                    NutritionVersions = reader.IsDBNull(16) ? null : reader.GetFieldValue<Guid[]>(16),
                    NutritionRecords = reader.GetFieldValue<Guid[]>(17),
                }));
            }
        }

        var links = new Dictionary<Guid, (Guid Id, string Owner)>();
        await using (var command = await CommandAsync("SELECT encounter_id, id, owner FROM billing_link.visit_link WHERE tenant_id = @t AND encounter_id = ANY(@e)", ct))
        {
            command.Parameters.AddWithValue("e", ids);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                links[reader.GetGuid(0)] = (reader.GetGuid(1), reader.GetString(2));
            }
        }

        var resolutions = new List<(Guid Encounter, SnapResolution Row)>();
        await using (var command = await CommandAsync("""
            SELECT encounter_id, id, kind, submission_id, seq, record_change_count, prescription_versions, idempotency_key, disease_versions,
                   lab_order_versions, nutrition_record_versions
            FROM billing_link.manual_resolution WHERE tenant_id = @t AND encounter_id = ANY(@e) ORDER BY seq
            """, ct))
        {
            command.Parameters.AddWithValue("e", ids);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                resolutions.Add((reader.GetGuid(0), new SnapResolution(reader.GetGuid(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetGuid(3), reader.GetInt64(4),
                    reader.IsDBNull(5) ? null : reader.GetInt32(5), reader.IsDBNull(6) ? null : reader.GetFieldValue<Guid[]>(6), reader.GetGuid(7))
                {
                    DiseaseVersions = reader.IsDBNull(8) ? null : reader.GetFieldValue<Guid[]>(8),
                    LabOrderVersions = reader.IsDBNull(9) ? null : reader.GetFieldValue<Guid[]>(9),
                    NutritionRecordVersions = reader.IsDBNull(10) ? null : reader.GetFieldValue<Guid[]>(10),
                }));
            }
        }

        return ids.ToDictionary(EncounterId.From, id => new EncounterLedger
        {
            Encounter = EncounterId.From(id),
            Submissions = submissions.Where(x => x.Encounter == id).Select(x => x.Row).ToList(),
            LinkOwner = links.TryGetValue(id, out var l) ? l.Owner : null,
            LinkId = links.TryGetValue(id, out var l2) ? l2.Id : null,
            Resolutions = resolutions.Where(x => x.Encounter == id).Select(x => x.Row).ToList(),
            Now = now,
            Deadline = options.AttemptDeadline,
        });
    }
}
