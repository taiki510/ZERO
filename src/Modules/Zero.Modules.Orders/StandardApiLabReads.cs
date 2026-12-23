using System.Text.Json.Serialization;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;

namespace Zero.Modules.Orders;

/// <summary>検査結果の報告のID（orders.lab_report の行）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<LabReportId>))]
public readonly record struct LabReportId : IGuidIdentifier<LabReportId>
{
    public LabReportId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(LabReportId));

    public Guid Value { get; }

    public static LabReportId From(Guid value) => new(value);

    public static LabReportId New() => new(Guid.NewGuid());

    public static bool TryParse(string? text, out LabReportId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>指示の期間を、どの日付で絞るか（docs/specs/missed-lab-follow-up.md 4.1節）。</summary>
public enum StandardLabOrderPeriod
{
    /// <summary>確定した日（FinalizedAt の日本時間の日付）。</summary>
    Finalized,

    /// <summary>検査の日（OccurrenceDate）。日付のない指示（次回の受診時）は当たらない。</summary>
    Occurrence,
}

/// <summary>
/// 確定した外注の検査の指示の、日付と状態だけ（4.1節、ADR-0060）。検査の名前・符号・件数・検体・緊急の印・指示した医師・院内か外注かの項目を置かない（出しようがない形にする）。
/// <paramref name="OccurrenceDate"/> は、当日なら指示を出した受付の診療日、日付の指定ならその日、次回の受診時なら null。
/// </summary>
public sealed record StandardLabOrder(LabOrderId LabOrderId, PatientId PatientId, EncounterId EncounterId, DateTimeOffset FinalizedAt, DateOnly? OccurrenceDate, bool Cancelled);

/// <summary>
/// 患者に結び付いている（取り消していない）検査結果の報告の、有無が分かる値だけ（4.1節、ADR-0060）。値・検査の名前・検査会社・受付番号・緊急の印の項目を置かない。
/// 患者は結び付けの患者。<paramref name="LabOrderId"/> は、指示を選ばずに患者だけへ結び付けた報告なら null。
/// </summary>
public sealed record StandardLabReport(LabReportId LabReportId, PatientId PatientId, LabOrderId? LabOrderId, DateOnly CollectedOn);

/// <summary>
/// 標準 API のための、検査の指示と結果の有無の読み（docs/specs/missed-lab-follow-up.md 4.1節、ADR-0060）。使ってよいのは FhirApi だけ
/// （認可と閲覧の記録は FhirApi の側で行う。ADR-0034。参照できる部品は Issue417BatchStructureAcceptanceTests が限る）。
/// 行単位のセキュリティで、いまの医療機関の行だけを読む。患者ごとに <c>limitPerPatient</c> 件まで返す（上限を超えたかを呼ぶ側が見分けるときは、上限＋1を渡す）。
/// </summary>
public interface IStandardApiLabReads
{
    /// <summary>
    /// 患者ごとの、確定した外注の指示（取消したものは Cancelled = true）。下書き・破棄・院内の指示は返さない。
    /// 院内を除くのは、結果を ZERO に記録する道が外注にしかないため（2.4節。院内の結果を入れる道を作るときに外す）。
    /// </summary>
    Task<IReadOnlyDictionary<PatientId, IReadOnlyList<StandardLabOrder>>> ListOrdersForPatientsAsync(
        IReadOnlyCollection<PatientId> patients, StandardLabOrderPeriod period, DateOnly? fromDate, DateOnly? toDate, int limitPerPatient, CancellationToken cancellationToken);

    /// <summary>患者ごとの、取り消していない結び付けのある報告。期間は採取日。照合できていない報告は返さない（どの患者のものとも決まっていない）。</summary>
    Task<IReadOnlyDictionary<PatientId, IReadOnlyList<StandardLabReport>>> ListReportsForPatientsAsync(
        IReadOnlyCollection<PatientId> patients, DateOnly? fromDate, DateOnly? toDate, int limitPerPatient, CancellationToken cancellationToken);
}

/// <summary><see cref="IStandardApiLabReads"/> の実装。並びと患者ごとの上限は DB で決める（巨大な患者の行をすべて読み込まない）。</summary>
internal sealed class StandardApiLabReads(PrescriptionStore db) : IStandardApiLabReads
{
    public async Task<IReadOnlyDictionary<PatientId, IReadOnlyList<StandardLabOrder>>> ListOrdersForPatientsAsync(
        IReadOnlyCollection<PatientId> patients, StandardLabOrderPeriod period, DateOnly? fromDate, DateOnly? toDate, int limitPerPatient, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patients);
        ArgumentOutOfRangeException.ThrowIfLessThan(limitPerPatient, 1);
        if (patients.Count == 0)
        {
            return new Dictionary<PatientId, IReadOnlyList<StandardLabOrder>>();
        }

        var periodDate = period switch
        {
            StandardLabOrderPeriod.Finalized => "x.finalized_on",
            StandardLabOrderPeriod.Occurrence => "x.occurrence_on",
            _ => throw new ArgumentOutOfRangeException(nameof(period), period, null),
        };

        // 版は、訂正の版に指されていない最新の版（取消した指示も返す）。occurrence_on が NULL（次回の受診時）の指示は、検査の日で絞ると当たらない。
        var rows = await db.QueryAsync($"""
            SELECT y.lab_order_id, y.patient_id, y.encounter_id, y.finalized_at, y.occurrence_on, y.cancelled
            FROM (
                SELECT x.*, row_number() OVER (PARTITION BY x.patient_id ORDER BY x.finalized_at, x.lab_order_id) AS n
                FROM (
                    SELECT v.lab_order_id, v.patient_id, o.encounter_id, v.finalized_at,
                        (v.finalized_at AT TIME ZONE 'Asia/Tokyo')::date AS finalized_on,
                        CASE c.timing WHEN 'same_day' THEN o.service_date WHEN 'date' THEN c.scheduled_on END AS occurrence_on,
                        EXISTS (SELECT 1 FROM orders.lab_order_cancellation z WHERE z.tenant_id = v.tenant_id AND z.lab_order_id = v.lab_order_id) AS cancelled
                    FROM orders.lab_order_version v
                    JOIN orders.lab_order o ON o.tenant_id = v.tenant_id AND o.id = v.lab_order_id
                    JOIN orders.lab_order_content c ON c.tenant_id = v.tenant_id AND c.id = v.content_id
                    WHERE v.patient_id = ANY(@p) AND c.destination = 'outside'
                      AND NOT EXISTS (SELECT 1 FROM orders.lab_order_version s WHERE s.tenant_id = v.tenant_id AND s.supersedes_version_id = v.id)
                ) x
                WHERE (@from::date IS NULL OR {periodDate} >= @from::date) AND (@to::date IS NULL OR {periodDate} <= @to::date)
                  AND (NOT @dated OR x.occurrence_on IS NOT NULL)
            ) y
            WHERE y.n <= @limit ORDER BY y.patient_id, y.n
            """,
            r => new StandardLabOrder(LabOrderId.From(r.GetGuid(0)), PatientId.From(r.GetGuid(1)), EncounterId.From(r.GetGuid(2)), r.GetFieldValue<DateTimeOffset>(3),
                r.IsDBNull(4) ? null : r.GetFieldValue<DateOnly>(4), r.GetBoolean(5)),
            cancellationToken,
            ("p", Ids(patients)), ("from", fromDate), ("to", toDate), ("dated", period == StandardLabOrderPeriod.Occurrence), ("limit", limitPerPatient));
        return rows.GroupBy(r => r.PatientId).ToDictionary(g => g.Key, g => (IReadOnlyList<StandardLabOrder>)g.ToList());
    }

    public async Task<IReadOnlyDictionary<PatientId, IReadOnlyList<StandardLabReport>>> ListReportsForPatientsAsync(
        IReadOnlyCollection<PatientId> patients, DateOnly? fromDate, DateOnly? toDate, int limitPerPatient, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patients);
        ArgumentOutOfRangeException.ThrowIfLessThan(limitPerPatient, 1);
        if (patients.Count == 0)
        {
            return new Dictionary<PatientId, IReadOnlyList<StandardLabReport>>();
        }

        var rows = await db.QueryAsync($"""
            SELECT y.report_id, y.patient_id, y.lab_order_id, y.collected_on
            FROM (
                SELECT l.report_id, l.patient_id, l.lab_order_id, r.collected_on,
                    row_number() OVER (PARTITION BY l.patient_id ORDER BY r.collected_on, l.report_id) AS n
                FROM orders.lab_result_link l
                JOIN orders.lab_report r ON r.tenant_id = l.tenant_id AND r.id = l.report_id
                WHERE l.patient_id = ANY(@p) AND {LabResultStore.LiveLinkCondition}
                  AND (@from::date IS NULL OR r.collected_on >= @from::date) AND (@to::date IS NULL OR r.collected_on <= @to::date)
            ) y
            WHERE y.n <= @limit ORDER BY y.patient_id, y.n
            """,
            r => new StandardLabReport(LabReportId.From(r.GetGuid(0)), PatientId.From(r.GetGuid(1)), r.IsDBNull(2) ? null : LabOrderId.From(r.GetGuid(2)), r.GetFieldValue<DateOnly>(3)),
            cancellationToken,
            ("p", Ids(patients)), ("from", fromDate), ("to", toDate), ("limit", limitPerPatient));
        return rows.GroupBy(r => r.PatientId).ToDictionary(g => g.Key, g => (IReadOnlyList<StandardLabReport>)g.ToList());
    }

    private static Guid[] Ids(IReadOnlyCollection<PatientId> patients) => patients.Select(p => p.Value).Distinct().ToArray();
}
