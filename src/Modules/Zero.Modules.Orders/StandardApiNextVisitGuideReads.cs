using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;

namespace Zero.Modules.Orders;

/// <summary>標準 API に渡す、次回の目安の状態（docs/specs/next-visit-follow-up.md 4.2節の表）。</summary>
public enum StandardNextVisitGuideStatus
{
    /// <summary>記録（目安の日がある）。</summary>
    Set,

    /// <summary>医師が「次回を出さない」とした。</summary>
    Withdrawn,

    /// <summary>なかったもの：取り違えで取り除いた目安と、取り消した受付の目安（今の版の種類によらない）。</summary>
    EnteredInError,
}

/// <summary>
/// 次回の目安の今の版の、判定に要る値だけ（4.1節、ADR-0064）。メモとその有無・期間の指定・記録した医師・記録した時刻・取り除きの理由・版の番号の項目を置かない（出しようがない形にする）。
/// <paramref name="BaseDate"/> は基準の日（目安を記録した受付の診療日）。<paramref name="TargetDate"/> は「記録」のときだけ。
/// </summary>
public sealed record StandardNextVisitGuide(
    NextVisitGuideId GuideId, PatientId PatientId, EncounterId EncounterId, DateOnly BaseDate, StandardNextVisitGuideStatus Status, DateOnly? TargetDate);

/// <summary>
/// 標準 API のための、次回の目安の読み（docs/specs/next-visit-follow-up.md 4.1節、ADR-0064）。使ってよいのは FhirApi だけ
/// （認可と閲覧の記録は FhirApi の側で行う。ADR-0034。参照できる部品は Issue417BatchStructureAcceptanceTests が限る）。
/// 行単位のセキュリティで、いまの医療機関の行だけを読む。作業の単位のトランザクションの中で呼ぶ。
/// </summary>
public interface IStandardApiNextVisitGuideReads
{
    /// <summary>
    /// 患者ごとの目安の今の版（取り除いたものも返す）。<paramref name="fromBaseDate"/> は基準の日の下限（その日を含む）。
    /// 患者ごとに <paramref name="limitPerPatient"/> 件まで返す（上限を超えたかを呼ぶ側が見分けるときは、上限＋1を渡す）。目安のない患者は結果に含めない。
    /// </summary>
    Task<IReadOnlyDictionary<PatientId, IReadOnlyList<StandardNextVisitGuide>>> ListForPatientsAsync(
        IReadOnlyCollection<PatientId> patients, DateOnly? fromBaseDate, int limitPerPatient, CancellationToken cancellationToken);
}

/// <summary><see cref="IStandardApiNextVisitGuideReads"/> の実装。並びと患者ごとの上限は DB で決める。受付が取り消されたかは Reception の公開の読みに聞く（表を直接読まない）。</summary>
internal sealed class StandardApiNextVisitGuideReads(PrescriptionStore db, INextVisitFacts facts) : IStandardApiNextVisitGuideReads
{
    public async Task<IReadOnlyDictionary<PatientId, IReadOnlyList<StandardNextVisitGuide>>> ListForPatientsAsync(
        IReadOnlyCollection<PatientId> patients, DateOnly? fromBaseDate, int limitPerPatient, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patients);
        ArgumentOutOfRangeException.ThrowIfLessThan(limitPerPatient, 1);
        if (patients.Count == 0)
        {
            return new Dictionary<PatientId, IReadOnlyList<StandardNextVisitGuide>>();
        }

        var rows = await db.QueryAsync("""
            SELECT y.id, y.patient_id, y.encounter_id, y.service_date, y.kind, y.removal_cause, y.target_date
            FROM (
                SELECT g.id, g.patient_id, g.encounter_id, g.service_date, v.kind, v.removal_cause, v.target_date,
                    row_number() OVER (PARTITION BY g.patient_id ORDER BY g.service_date, g.id) AS n
                FROM orders.next_visit_guide g
                JOIN orders.next_visit_guide_version v ON v.tenant_id = g.tenant_id AND v.guide_id = g.id
                  AND v.version_number = (SELECT max(m.version_number) FROM orders.next_visit_guide_version m WHERE m.tenant_id = g.tenant_id AND m.guide_id = g.id)
                WHERE g.patient_id = ANY(@p) AND (@from::date IS NULL OR g.service_date >= @from::date)
            ) y
            WHERE y.n <= @limit ORDER BY y.patient_id, y.n
            """,
            r => (Guide: NextVisitGuideId.From(r.GetGuid(0)), Patient: PatientId.From(r.GetGuid(1)), Encounter: EncounterId.From(r.GetGuid(2)), BaseDate: r.GetFieldValue<DateOnly>(3),
                Kind: NextVisitGuideCodes.CurrentKind(r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5)), Target: r.IsDBNull(6) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(6)),
            cancellationToken,
            ("p", patients.Select(p => p.Value).Distinct().ToArray()), ("from", fromBaseDate), ("limit", limitPerPatient));

        // 取り違えは受付の状態によらず「なかったもの」なので、受付を聞くのはそれ以外だけ。見えない受付は「取り消した」と同じに扱う（6.7 の1と同じ側に倒す）。
        var asked = rows.Where(r => r.Kind != NextVisitGuideCodes.Mixup).Select(r => r.Encounter).ToHashSet();
        var live = await facts.LiveEncountersAsync(asked, cancellationToken);
        if (!live.IsSubsetOf(asked))
        {
            throw new InvalidOperationException("取り消していない受付の読みが、渡していない受付を返しました。");
        }

        return rows.Select(r =>
        {
            var status = r.Kind switch
            {
                NextVisitGuideCodes.Mixup => StandardNextVisitGuideStatus.EnteredInError,
                _ when !live.Contains(r.Encounter) => StandardNextVisitGuideStatus.EnteredInError,
                NextVisitGuideCodes.Set => StandardNextVisitGuideStatus.Set,
                NextVisitGuideCodes.Withdrawn => StandardNextVisitGuideStatus.Withdrawn,
                _ => throw new InvalidOperationException("次回の目安の種類が一覧にありません。"),
            };
            return new StandardNextVisitGuide(r.Guide, r.Patient, r.Encounter, r.BaseDate, status, status == StandardNextVisitGuideStatus.Set ? r.Target : null);
        }).GroupBy(g => g.PatientId).ToDictionary(g => g.Key, g => (IReadOnlyList<StandardNextVisitGuide>)g.ToList());
    }
}
