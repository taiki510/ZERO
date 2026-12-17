using System.Data.Common;
using Npgsql;
using NpgsqlTypes;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Reception;

/// <summary>「目安はあるが予約がない」の判定に渡す、患者と基準の日（基にする目安の受付の診療日）の組（docs/specs/next-visit-guide.md 4.2・6.7 の2）。</summary>
public sealed record NextVisitFactQuery(PatientId PatientId, DateOnly BaseDate);

/// <summary>基準の日より後の、最後に取り消した予約（予約の日・取り消した日時・理由の種類）。取り消しの理由の文は持たない。</summary>
public sealed record NextVisitCancellation(AppointmentId AppointmentId, DateOnly AppointmentDate, DateTimeOffset CancelledAt, string CancelReasonKind);

/// <summary>
/// 患者ごとの、基準の日より後の予約と受付の事実（6.7 の2・4）。
/// <paramref name="CountedAppointments"/> は数える予約（予約済み・来院せず）の数、<paramref name="LatestVisitAfter"/> は取り消していない受付の最新の診療日。
/// </summary>
public sealed record NextVisitFact(
    PatientId PatientId, DateOnly BaseDate, int CountedAppointments, DateOnly? EarliestCountedDate, NextVisitCancellation? LatestCancellation, DateOnly? LatestVisitAfter);

/// <summary>
/// 次回の目安の判定のための、予約と受付の事実の読み（Reception が定め、Reception が実装する公開の読み。next-visit-guide.md 4.2・4.3、ADR-0051 の決定3）。
/// どの予約の状態を「数える予約」とするか（予約済み・来院せず。来院・受診済みは受診として受付の側で数える）と、「取り消した受付」の意味は、ここだけで決める。
/// 作業の単位のトランザクションの中で呼ぶ。患者ごと・受付ごとに往復しない（どちらの読みも1回の照会）。
/// </summary>
public interface INextVisitFacts
{
    /// <summary>患者と基準の日の組ごとの事実。結果は患者IDを鍵にする（並びの位置で組み合わせない。HZ-010）。同じ患者を2回渡さない。</summary>
    Task<IReadOnlyDictionary<PatientId, NextVisitFact>> GetAsync(IReadOnlyCollection<NextVisitFactQuery> queries, CancellationToken cancellationToken);

    /// <summary>
    /// 渡した受付のうち、取り消していない受付の ID（#866、3.7）。見えない受付（別の医療機関・実在しない）は返さない（呼ぶ側は除く側＝載る側に倒す）。
    /// </summary>
    Task<IReadOnlySet<EncounterId>> LiveEncountersAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken);
}

/// <summary>受付一覧の行の「次の予約」（6.5）。</summary>
internal sealed record NextAppointmentFact(AppointmentId AppointmentId, DateOnly ServiceDate, TimeOnly StartTime, string Kind, string Status);

/// <summary>
/// <see cref="INextVisitFacts"/> の実装と、受付一覧の「次の予約」（6.5）。数える予約の定義（<see cref="CountedStatusSql"/>）を両方が使う。
/// SQL の文はこのクラスの定数だけで、値はすべて引数で渡す。行単位のセキュリティが医療機関を絞る。
/// </summary>
internal sealed class NextVisitFactsStore(IUnitOfWork unitOfWork) : INextVisitFacts
{
    /// <summary>数える予約の状態（予約済み・来院せず。6.7 の2）。来院・受診済みは数えない（受診として受付に表れる）。</summary>
    internal const string CountedStatusSql = "'" + AppointmentCodes.Booked + "','" + AppointmentCodes.NoShow + "'";

    private async Task<NpgsqlBatch> BatchAsync(string sql, CancellationToken ct, params NpgsqlParameter[] parameters)
    {
        await unitOfWork.BeginAsync(ct);
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.AddRange(parameters);
        return new NpgsqlBatch((NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction) { BatchCommands = { command } };
    }

    private static T? Nullable<T>(DbDataReader r, int i)
        where T : struct => r.IsDBNull(i) ? null : r.GetFieldValue<T>(i);

    public async Task<IReadOnlyDictionary<PatientId, NextVisitFact>> GetAsync(IReadOnlyCollection<NextVisitFactQuery> queries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queries);
        var result = new Dictionary<PatientId, NextVisitFact>();
        if (queries.Count == 0)
        {
            return result;
        }

        var list = queries.ToList();
        if (list.Select(q => q.PatientId).Distinct().Count() != list.Count)
        {
            throw new ArgumentException("同じ患者を2回渡しました。", nameof(queries));
        }

        await using var batch = await BatchAsync($"""
            SELECT q.patient_id, q.base_date,
                   (SELECT count(*) FROM reception.appointment a
                      JOIN reception.appointment_state s ON s.tenant_id = a.tenant_id AND s.appointment_id = a.id
                     WHERE a.patient_id = q.patient_id AND s.service_date > q.base_date AND s.status IN ({CountedStatusSql})) AS counted,
                   (SELECT min(s.service_date) FROM reception.appointment a
                      JOIN reception.appointment_state s ON s.tenant_id = a.tenant_id AND s.appointment_id = a.id
                     WHERE a.patient_id = q.patient_id AND s.service_date > q.base_date AND s.status IN ({CountedStatusSql})) AS earliest,
                   c.appointment_id, c.service_date, c.changed_at, c.cancel_reason_kind,
                   (SELECT max(e.service_date) FROM reception.encounter e
                      JOIN reception.encounter_state es ON es.tenant_id = e.tenant_id AND es.encounter_id = e.id
                     WHERE e.patient_id = q.patient_id AND e.service_date > q.base_date AND es.status <> '{EncounterStatusCodes.Cancelled}') AS latest_visit
            FROM unnest(@p, @d) AS q(patient_id, base_date)
            LEFT JOIN LATERAL (
                SELECT a.id AS appointment_id, s.service_date, ev.changed_at, ev.cancel_reason_kind
                FROM reception.appointment a
                JOIN reception.appointment_state s ON s.tenant_id = a.tenant_id AND s.appointment_id = a.id
                JOIN reception.appointment_event ev ON ev.tenant_id = a.tenant_id AND ev.appointment_id = a.id AND ev.sequence = s.last_sequence
                WHERE a.patient_id = q.patient_id AND s.service_date > q.base_date AND s.status = '{AppointmentCodes.Cancelled}'
                ORDER BY ev.changed_at DESC, a.id DESC
                LIMIT 1) c ON true
            """, cancellationToken,
            new NpgsqlParameter("p", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = list.Select(q => q.PatientId.Value).ToArray() },
            new NpgsqlParameter("d", NpgsqlDbType.Array | NpgsqlDbType.Date) { Value = list.Select(q => q.BaseDate).ToArray() });
        await using var reader = await batch.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var patient = PatientId.From(reader.GetGuid(0));
            var cancellation = reader.IsDBNull(4)
                ? null
                : new NextVisitCancellation(AppointmentId.From(reader.GetGuid(4)), reader.GetFieldValue<DateOnly>(5), reader.GetFieldValue<DateTimeOffset>(6),
                    reader.GetString(7));
            result[patient] = new NextVisitFact(patient, reader.GetFieldValue<DateOnly>(1), checked((int)reader.GetInt64(2)), Nullable<DateOnly>(reader, 3), cancellation,
                Nullable<DateOnly>(reader, 8));
        }

        return result;
    }

    public async Task<IReadOnlySet<EncounterId>> LiveEncountersAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encounters);
        var result = new HashSet<EncounterId>();
        if (encounters.Count == 0)
        {
            return result;
        }

        await using var batch = await BatchAsync($"""
            SELECT e.id FROM reception.encounter e
            JOIN reception.encounter_state s ON s.tenant_id = e.tenant_id AND s.encounter_id = e.id
            WHERE e.id = ANY(@e) AND s.status <> '{EncounterStatusCodes.Cancelled}'
            """, cancellationToken,
            new NpgsqlParameter("e", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = encounters.Select(e => e.Value).Distinct().ToArray() });
        await using var reader = await batch.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(EncounterId.From(reader.GetGuid(0)));
        }

        return result;
    }

    /// <summary>
    /// 受付ごとの「次の予約」（6.5）：その受付の患者の、受付の診療日より後の、数える予約のうち予約の日・時刻が最も早いもの。行ごとにその行の受付の患者で引き、
    /// 結果は受付の ID を鍵にする（NV-19。HZ-010）。1回の照会。予約のない受付は結果に含めない。
    /// </summary>
    internal async Task<IReadOnlyDictionary<EncounterId, NextAppointmentFact>> NextAppointmentsAsync(
        IReadOnlyCollection<(EncounterId Encounter, PatientId Patient, DateOnly ServiceDate)> encounters, CancellationToken cancellationToken)
    {
        var result = new Dictionary<EncounterId, NextAppointmentFact>();
        if (encounters.Count == 0)
        {
            return result;
        }

        var list = encounters.ToList();
        await using var batch = await BatchAsync($"""
            SELECT q.encounter_id, n.appointment_id, n.service_date, n.start_time, n.kind, n.status
            FROM unnest(@e, @p, @d) AS q(encounter_id, patient_id, service_date)
            JOIN LATERAL (
                SELECT a.id AS appointment_id, s.service_date, ev.start_time, ev.kind, s.status
                FROM reception.appointment a
                JOIN reception.appointment_state s ON s.tenant_id = a.tenant_id AND s.appointment_id = a.id
                JOIN reception.appointment_event ev ON ev.tenant_id = a.tenant_id AND ev.appointment_id = a.id AND ev.sequence = s.last_sequence
                WHERE a.patient_id = q.patient_id AND s.service_date > q.service_date AND s.status IN ({CountedStatusSql})
                ORDER BY s.service_date, ev.start_time, a.id
                LIMIT 1) n ON true
            """, cancellationToken,
            new NpgsqlParameter("e", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = list.Select(x => x.Encounter.Value).ToArray() },
            new NpgsqlParameter("p", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = list.Select(x => x.Patient.Value).ToArray() },
            new NpgsqlParameter("d", NpgsqlDbType.Array | NpgsqlDbType.Date) { Value = list.Select(x => x.ServiceDate).ToArray() });
        await using var reader = await batch.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result[EncounterId.From(reader.GetGuid(0))] = new NextAppointmentFact(AppointmentId.From(reader.GetGuid(1)), reader.GetFieldValue<DateOnly>(2),
                reader.GetFieldValue<TimeOnly>(3), reader.GetString(4), reader.GetString(5));
        }

        return result;
    }
}
