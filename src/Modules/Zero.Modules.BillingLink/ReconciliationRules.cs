using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;

namespace Zero.Modules.BillingLink;

/// <summary>照合の行の種類（reconciliation_item.kind。docs/specs/billing-link-m3.md 13.3）。</summary>
internal static class ReconciliationKinds
{
    public const string Match = "match";
    public const string Mismatch = "mismatch";
    public const string ZeroOnly = "zero_only";
    public const string ReceiptOnly = "receipt_only";
}

/// <summary>照合の実行の結果（reconciliation_run.outcome）。</summary>
internal static class ReconciliationOutcomes
{
    public const string Completed = "completed";
    public const string CouldNotReconcile = "could_not_reconcile";

    /// <summary>中途データの一覧を読めなかった（受付の一覧の不明の原因とは別の符号）。</summary>
    public const string MedicalDataListUnavailable = "medical_data_list_unavailable";
}

/// <summary>食い違いの理由（reconciliation_item.reasons。13.3 の表）。</summary>
internal static class ReconciliationReasons
{
    public const string PatientNumber = "patient_number";
    public const string Department = "department";
    public const string Physician = "physician";
    public const string VisitTime = "visit_time";
    public const string ReceiptVisitMissing = "receipt_visit_missing";
    public const string ZeroEncounterCancelled = "zero_encounter_cancelled";
    public const string MedicalDataMissing = "medical_data_missing";
    public const string MedicalDataExtra = "medical_data_extra";
    public const string MedicalDataLeft = "medical_data_left";
    public const string MedicalDataUnsettled = "medical_data_unsettled";
    public const string MedicalDataFixedAtReceipt = "medical_data_fixed_at_receipt";

    /// <summary>削除を送ったが消えていない（拒否・まだ残っている・届かなかったなど）中途データが、レセコンに残っている（HZ-111。PR #482 の臨床安全の必須1）。</summary>
    public const string MedicalDataDeletionNotDone = "medical_data_deletion_not_done";
}

/// <summary>
/// ZERO の側の1つの受付（その日に来院の送信か受付の結び付けがある受付）。値は台帳・結び付け・受付の状態から作る。
/// <paramref name="VisitState"/> は来院の送信の最後の試行の状態（<see cref="EncounterLedger.StateOf"/>）、送信がなく receipt_system の結び付けだけなら "linked"。
/// </summary>
internal sealed record ReconZeroVisit(
    EncounterId Encounter, PatientId Patient, Guid? SubmissionId, string? SubmissionNumber, string? SubmissionDepartment, string? PhysicianCode, TimeOnly? VisitTime,
    Guid? LinkId, string? LinkRef, string? LinkOwner, string? LinkNumber, string? LinkDepartment, string? VisitState, bool EncounterAlreadyLinkedUnknown, bool Cancelled)
{
    /// <summary>中途データの比べの理由（中途データがない・比べないなら空）。</summary>
    public IReadOnlyList<string> MedicalReasons { get; init; } = [];

    public override string ToString() => "ReconZeroVisit(***)";
}

/// <summary>照合の1行（reconciliation_item）。<see cref="ToString"/> は値を伏せる（患者番号・受付の識別子をログに出さない）。</summary>
internal sealed record ReconItem(
    int Seq, string Kind, EncounterId? Encounter, PatientId? Patient, Guid? SubmissionId, Guid? LinkId, string? ExternalVisitRef, string? ZeroVisitState,
    bool ZeroEncounterCancelled, IReadOnlyList<string> Reasons, bool OwnerSplitSign, bool EncounterAlreadyLinkedUnknown,
    string? ReceiptPatientNumber, string? ReceiptDepartmentCode, string? ReceiptPhysicianCode, TimeOnly? ReceiptVisitTime, EncounterId? RelatedEncounter)
{
    public override string ToString() => $"ReconItem({Kind})";
}

/// <summary>中途データの最大の世代について、ZERO がレセコンにあると考えている形（13.4）。</summary>
internal enum MedicalExpectation
{
    /// <summary>レセコンにこの識別子の中途データがあるはず（受理か一致した照会）。</summary>
    Present,

    /// <summary>レセコンに ZERO の中途データはないはず（削除済み、拒否・届かなかった、まだ送っていない）。</summary>
    Absent,

    /// <summary>決められない（送信中・不明・一部だけ・相違・削除の途中）。一致とは数えない。</summary>
    Unsettled,

    /// <summary>
    /// 削除を送ったが消えていない（削除の結果が拒否・まだ残っている・届かなかった・認証の失敗・他端末で使用中）。ZERO は消したいので、
    /// レセコンにないはずの扱いで比べ、残っていれば <see cref="ReconciliationReasons.MedicalDataDeletionNotDone"/>。元の世代の受理で「あるはず」としない。
    /// </summary>
    DeletionNotDone,
}

/// <summary>
/// 照合の分け方（docs/specs/billing-link-m3.md 13.3・13.4、REQ-504 の1、HZ-107・HZ-123・HZ-111）。DB も部品も呼ばない純粋な決め方で、操作の口と単体の試験が使う。
/// </summary>
internal static class ReconciliationRules
{
    /// <summary>
    /// ZERO の側の受付とレセコンの一覧を比べて行を作る。並びは ZERO の受付（受付時刻の順）→ レセコンにだけある受付（受付時刻の順）。
    /// 結び付けはその医療機関・その日の行だけを受け取る前提で、レセコンの受付は識別子だけで突き合わせる（その日の結び付けの一意制約と同じ鍵）。
    /// </summary>
    public static IReadOnlyList<ReconItem> Classify(
        IReadOnlyList<ReconZeroVisit> zero, IReadOnlyList<ReceiptVisitListItem> receipt, string owner, IReadOnlyDictionary<string, PatientId> patientsByNumber)
    {
        ArgumentNullException.ThrowIfNull(zero);
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(patientsByNumber);
        var byRef = new Dictionary<string, ReceiptVisitListItem>(StringComparer.Ordinal);
        foreach (var item in receipt)
        {
            byRef.TryAdd(item.Ref.Value, item);
        }

        var items = new List<ReconItem>();
        var linkedRefs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var z in zero.OrderBy(z => z.VisitTime ?? TimeOnly.MaxValue).ThenBy(z => z.Encounter.Value))
        {
            if (z.LinkRef is null)
            {
                // 結び付けがない（受理していない）送信：レセコンに ZERO の受付として確かめられたものはない。
                items.Add(new ReconItem(items.Count + 1, ReconciliationKinds.ZeroOnly, z.Encounter, z.Patient, z.SubmissionId, null, null, z.VisitState, z.Cancelled, [],
                    false, z.EncounterAlreadyLinkedUnknown, null, null, null, null, null));
                continue;
            }

            linkedRefs.Add(z.LinkRef);
            var reasons = new List<string>();
            byRef.TryGetValue(z.LinkRef, out var found);
            if (found is null)
            {
                // レセコンの側で取り消された（か、一覧から消えた）。ZERO の受付も取消なら、両方で取り消してあるので食い違いではない。
                if (!z.Cancelled)
                {
                    reasons.Add(ReconciliationReasons.ReceiptVisitMissing);
                }
            }
            else
            {
                // ZERO で取り消したのにレセコンの受付が生きている（取り残し。HZ-123）。「レセコンで取り消した」の記録があっても、一覧にあれば食い違い。
                if (z.Cancelled)
                {
                    reasons.Add(ReconciliationReasons.ZeroEncounterCancelled);
                }

                reasons.AddRange(CompareVisit(z, found));
            }

            reasons.AddRange(z.MedicalReasons);
            var distinct = reasons.Distinct(StringComparer.Ordinal).ToList();
            items.Add(new ReconItem(items.Count + 1, distinct.Count > 0 ? ReconciliationKinds.Mismatch : ReconciliationKinds.Match, z.Encounter, z.Patient, z.SubmissionId,
                z.LinkId, z.LinkRef, z.VisitState, z.Cancelled, distinct, false, z.EncounterAlreadyLinkedUnknown,
                found?.Patient.Value, found?.Department.Value, found?.Facts.Physician?.Value, found?.Facts.VisitTime, null));
        }

        // レセコンにだけある受付。持ち主が zero なら、ORCA の受付画面でも受け付けた兆し（持ち主が2つ。ADR-0035）。
        foreach (var r in receipt.Where(r => !linkedRefs.Contains(r.Ref.Value)).OrderBy(r => r.Facts.VisitTime ?? TimeOnly.MaxValue).ThenBy(r => r.Ref.Value, StringComparer.Ordinal))
        {
            PatientId? patient = patientsByNumber.TryGetValue(r.Patient.Value, out var p) ? p : null;
            items.Add(new ReconItem(items.Count + 1, ReconciliationKinds.ReceiptOnly, null, patient, null, null, r.Ref.Value, null, false, [], owner == Owners.Zero, false,
                r.Patient.Value, r.Department.Value, r.Facts.Physician?.Value, r.Facts.VisitTime, RelatedEncounter(zero, r)));
        }

        return items;
    }

    /// <summary>
    /// レセコンにだけある受付に、同じ患者番号・診療科で、ZERO の送信が受理にならなかった受付（結び付けがないか、原因 encounter_already_linked の不明）が1つだけあれば、その受付。
    /// 送信の応答が途切れた・重なった受付の相手を職員が見分けるため（取り消す相手を取り違えない。PR #481 の臨床安全の推奨2・3）。2つ以上なら決めない。
    /// </summary>
    private static EncounterId? RelatedEncounter(IReadOnlyList<ReconZeroVisit> zero, ReceiptVisitListItem receipt)
    {
        var candidates = zero.Where(z => (z.LinkRef is null || z.EncounterAlreadyLinkedUnknown) && z.SubmissionId is not null
            && string.Equals(z.SubmissionNumber, receipt.Patient.Value, StringComparison.Ordinal)
            && string.Equals(z.SubmissionDepartment, receipt.Department.Value, StringComparison.Ordinal)).Take(2).ToList();
        return candidates.Count == 1 ? candidates[0].Encounter : null;
    }

    /// <summary>
    /// 結び付けた受付の中身の比べ。患者番号・診療科は結び付けの値と、医師コード・受付時刻（分の単位。6.2.1）は ZERO が送った値と比べる。
    /// 相手が値を返さない項目は違いとして扱う（5節。合っていると推さない）。receipt_system の結び付けは、ZERO が医師・時刻を送っていないので比べない。
    /// </summary>
    private static IEnumerable<string> CompareVisit(ReconZeroVisit z, ReceiptVisitListItem found)
    {
        if (!string.Equals(z.LinkNumber, found.Patient.Value, StringComparison.Ordinal))
        {
            yield return ReconciliationReasons.PatientNumber;
        }

        if (!string.Equals(z.LinkDepartment, found.Department.Value, StringComparison.Ordinal))
        {
            yield return ReconciliationReasons.Department;
        }

        if (z.LinkOwner != Owners.Zero || z.PhysicianCode is null)
        {
            yield break; // receipt_system の結び付けと、M2.5 の行（医師コードを送っていない）
        }

        if (!string.Equals(z.PhysicianCode, found.Facts.Physician?.Value, StringComparison.Ordinal))
        {
            yield return ReconciliationReasons.Physician;
        }

        if (z.VisitTime is not { } sent || found.Facts.VisitTime is not { } seen || Minute(sent) != Minute(seen))
        {
            yield return ReconciliationReasons.VisitTime;
        }
    }

    private static TimeOnly Minute(TimeOnly time) => new(time.Hour, time.Minute);

    /// <summary>中途データの最大の世代について、ZERO がレセコンにあると考えている形（13.4 の表）。</summary>
    public static MedicalExpectation Expect(string state, string? deletion, string? reference)
    {
        if (deletion == Outcomes.Deleted)
        {
            return MedicalExpectation.Absent;
        }

        if (deletion is Outcomes.Rejected or Outcomes.StillPresent or Outcomes.NotDelivered or Outcomes.AuthFailure or Outcomes.OtherTerminalInUse)
        {
            return MedicalExpectation.DeletionNotDone;
        }

        if (deletion is not null)
        {
            return MedicalExpectation.Unsettled; // 削除の送信中・不明
        }

        return state switch
        {
            Outcomes.Accepted or Outcomes.AcceptedWithWarning or Outcomes.Found => reference is null ? MedicalExpectation.Unsettled : MedicalExpectation.Present,
            Outcomes.Rejected or Outcomes.NotDelivered or Outcomes.AuthFailure or Outcomes.OtherTerminalInUse or Outcomes.NotFound or "none" => MedicalExpectation.Absent,
            _ => MedicalExpectation.Unsettled,
        };
    }

    /// <summary>
    /// 中途データの比べの理由（13.4）。<paramref name="entries"/> はレセコンの一覧の識別子（読めなかったときは呼ばない）。
    /// <paramref name="fixedAtReceipt"/> は、最大の世代に「レセコンで直した」の記録がある（12.5 の最後の項：一致とは数えない）。
    /// </summary>
    public static IReadOnlyList<string> MedicalReasons(MedicalExpectation expectation, string? reference, IReadOnlyCollection<string> entries, bool fixedAtReceipt)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var reasons = new List<string>();
        switch (expectation)
        {
            case MedicalExpectation.Present:
                if (!entries.Contains(reference!, StringComparer.Ordinal))
                {
                    reasons.Add(ReconciliationReasons.MedicalDataMissing);
                }

                if (entries.Any(e => !string.Equals(e, reference, StringComparison.Ordinal)))
                {
                    reasons.Add(ReconciliationReasons.MedicalDataExtra);
                }

                break;
            case MedicalExpectation.Absent:
                if (entries.Count > 0)
                {
                    reasons.Add(ReconciliationReasons.MedicalDataLeft);
                }

                break;
            case MedicalExpectation.DeletionNotDone:
                if (entries.Count > 0)
                {
                    reasons.Add(ReconciliationReasons.MedicalDataDeletionNotDone);
                }

                break;
            default:
                reasons.Add(ReconciliationReasons.MedicalDataUnsettled);
                break;
        }

        if (fixedAtReceipt)
        {
            reasons.Add(ReconciliationReasons.MedicalDataFixedAtReceipt);
        }

        return reasons;
    }
}
