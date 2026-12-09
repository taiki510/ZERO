using Npgsql;
using NpgsqlTypes;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Reception;

namespace Zero.Modules.BillingLink;

/// <summary>「他端末使用中」の送り直しの候補・状態の元（billing-automation.md 7.1・9節）。最後の試行が「他端末使用中」の、最大の世代の送信。</summary>
internal sealed record BusySubmission(
    BillingSubmissionId Submission, string Kind, EncounterId Encounter, PatientId Patient, int LastAttemptNumber, DateTimeOffset LastFinishedAt, int Used, string? StopCode);

/// <summary>確定と同時の送信の仕事（billing_link.auto_send_request。8.2）と、その終わり（なければ null）。</summary>
internal sealed record AutoSendJob(
    Guid Id, EncounterId Encounter, PatientId Patient, DateOnly ServiceDate, Guid VisitKey, Guid MedicalDataKey, DateTimeOffset DetectedAt,
    string? Outcome, string? BlockedCode, string? BlockedKind);

/// <summary>仕事を進めるための受付の事実（8.3 の3）：世代1の中途データの送信の鍵、結び付けの有無、世代1の来院の送信の有無。</summary>
internal sealed record AutoSendFacts(Guid? MedicalDataKey, bool Linked, bool VisitSubmitted);

/// <summary>確定と同時の送信の終わり（auto_send_outcome.outcome。8.2）。</summary>
internal static class AutoSendOutcomes
{
    public const string Submitted = "submitted";
    public const string Superseded = "superseded";
    public const string Blocked = "blocked";
    public const string Expired = "expired";
    public const string Withdrawn = "withdrawn";
    public const string Imported = "imported";
}

/// <summary>
/// 会計連携の背景の処理の表（auto_send_request・auto_send_outcome・auto_resend_stop）と、背景の処理が読む台帳の読み（billing-automation.md 7〜9節）。
/// どれも今の医療機関の作業の単位のトランザクションの中で、行単位のセキュリティの内側で動く（5節の3。医療機関をまたぐ照会はしない）。表は追記だけ。
/// </summary>
internal sealed class BillingAutomationStore(IUnitOfWork unitOfWork, ITenantContext tenant)
{
    private const string BusySql = """
        SELECT s.id, s.kind, s.encounter_id, s.patient_id, a.attempt_number, r.finished_at,
               (SELECT count(*)::int FROM billing_link.submission_attempt x
                WHERE x.tenant_id = @t AND x.submission_id = s.id AND x.started_by_kind = 'auto_terminal_busy_resend'
                  AND x.attempt_number > coalesce((SELECT max(y.attempt_number) FROM billing_link.submission_attempt y
                                                   WHERE y.tenant_id = @t AND y.submission_id = s.id AND y.started_by_kind <> 'auto_terminal_busy_resend'), 0)),
               (SELECT st.stop_code FROM billing_link.auto_resend_stop st
                WHERE st.tenant_id = @t AND st.submission_id = s.id AND st.after_attempt_number = a.attempt_number)
        FROM billing_link.submission s
        JOIN LATERAL (SELECT a.id, a.attempt_number FROM billing_link.submission_attempt a
                      WHERE a.tenant_id = @t AND a.submission_id = s.id ORDER BY a.attempt_number DESC LIMIT 1) a ON true
        JOIN billing_link.submission_attempt_result r ON r.tenant_id = @t AND r.attempt_id = a.id
        WHERE s.tenant_id = @t AND s.kind IN ('visit_registration','medical_data')
          AND s.generation = (SELECT max(g.generation) FROM billing_link.submission g WHERE g.tenant_id = @t AND g.encounter_id = s.encounter_id AND g.kind = s.kind)
          AND r.outcome = 'other_terminal_in_use'
        """;

    private const string JobColumns = """
        q.id, q.encounter_id, q.patient_id, q.service_date, q.visit_idempotency_key, q.medical_data_idempotency_key, q.detected_at,
        o.outcome, o.blocked_code, o.blocked_kind
        """;

    /// <summary>
    /// 作業の単位の接続とトランザクションに、照会を結び付ける（@t にいまの医療機関を入れる）。照会の文は呼び出し側で定数として渡す
    /// （文を組み立てない。値はパラメータで渡す）。
    /// </summary>
    private async Task<NpgsqlCommand> CommandAsync(NpgsqlCommand command, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        command.Connection = (NpgsqlConnection)unitOfWork.Connection;
        command.Transaction = (NpgsqlTransaction)unitOfWork.Transaction;
        command.Parameters.AddWithValue("t", tenant.Required.Value);
        return command;
    }

    /// <summary>DB の今の時刻（一回りのはじめのトランザクションで読む。6.4）。</summary>
    public async Task<DateTimeOffset> DbNowAsync(CancellationToken ct)
    {
        // Npgsql は timestamptz のスカラーを既定で DateTime（UTC）として返すため、箱から DateTimeOffset へは取り出せない。
        // 型を指定して読む（#491 の動作確認の指摘）。
        await using var command = await CommandAsync(new NpgsqlCommand("SELECT now()"), ct);
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return reader.GetFieldValue<DateTimeOffset>(0);
    }

    // ---- 「他端末使用中」の送り直し（7節） ----

    /// <summary>送り直しの候補：最後の試行の結果の時刻が <paramref name="notBefore"/> 以後のもの（7.1。並びは最後の試行の時刻・送信のIDの順）。</summary>
    public async Task<IReadOnlyList<BusySubmission>> BusyCandidatesAsync(DateTimeOffset notBefore, CancellationToken ct)
    {
        await using var command = await CommandAsync(new NpgsqlCommand(BusySql + " AND r.finished_at >= @since ORDER BY r.finished_at, s.id"), ct);
        command.Parameters.AddWithValue("since", notBefore.ToUniversalTime());
        return await ReadBusyAsync(command, ct);
    }

    /// <summary>受付の集まりの「他端末使用中」の送信（状態の表示。9節）。</summary>
    public async Task<IReadOnlyList<BusySubmission>> BusyOfEncountersAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken ct)
    {
        if (encounters.Count == 0)
        {
            return [];
        }

        await using var command = await CommandAsync(new NpgsqlCommand(BusySql + " AND s.encounter_id = ANY(@e)"), ct);
        command.Parameters.AddWithValue("e", encounters.Select(e => e.Value).ToArray());
        return await ReadBusyAsync(command, ct);
    }

    private static async Task<IReadOnlyList<BusySubmission>> ReadBusyAsync(NpgsqlCommand command, CancellationToken ct)
    {
        var rows = new List<BusySubmission>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new BusySubmission(
                BillingSubmissionId.From(reader.GetGuid(0)), reader.GetString(1), EncounterId.From(reader.GetGuid(2)), PatientId.From(reader.GetGuid(3)),
                reader.GetInt32(4), reader.GetFieldValue<DateTimeOffset>(5), reader.GetInt32(6), reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return rows;
    }

    /// <summary>自動の送り直しが止まった記録を1行足す（7.3）。同じ試行の後の記録が既にあれば足さない。</summary>
    public async Task InsertStopAsync(BillingSubmissionId submission, int afterAttemptNumber, string code, CancellationToken ct)
    {
        await using var command = await CommandAsync(new NpgsqlCommand("""
            INSERT INTO billing_link.auto_resend_stop (tenant_id, submission_id, after_attempt_number, stop_code)
            VALUES (@t, @s, @n, @c) ON CONFLICT DO NOTHING
            """), ct);
        command.Parameters.AddWithValue("s", submission.Value);
        command.Parameters.AddWithValue("n", afterAttemptNumber);
        command.Parameters.AddWithValue("c", code);
        await command.ExecuteNonQueryAsync(ct);
    }

    // ---- 確定と同時の送信（8節） ----

    /// <summary>受付の集まりのうち、仕事がすでにある受付（8.1。日付を問わない。受付ごとに仕事は1つ）。</summary>
    public async Task<IReadOnlySet<EncounterId>> EncountersWithJobsAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken ct)
    {
        if (encounters.Count == 0)
        {
            return new HashSet<EncounterId>();
        }

        await using var command = await CommandAsync(new NpgsqlCommand("SELECT encounter_id FROM billing_link.auto_send_request WHERE tenant_id = @t AND encounter_id = ANY(@e)"), ct);
        command.Parameters.AddWithValue("e", encounters.Select(e => e.Value).ToArray());
        var found = new HashSet<EncounterId>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            found.Add(EncounterId.From(reader.GetGuid(0)));
        }

        return found;
    }

    /// <summary>仕事の行を足す（8.3 の2）。一意制約に当たったら（ほかの一回りが先に作った）足さずに null。</summary>
    public async Task<Guid?> InsertJobAsync(EncounterId encounter, PatientId patient, DateOnly serviceDate, string owner, CancellationToken ct)
    {
        var id = Guid.CreateVersion7();
        await using var command = await CommandAsync(new NpgsqlCommand("""
            INSERT INTO billing_link.auto_send_request (tenant_id, id, encounter_id, patient_id, service_date, owner, visit_idempotency_key, medical_data_idempotency_key)
            VALUES (@t, @id, @e, @p, @d, @o, @vk, @mk) ON CONFLICT (tenant_id, encounter_id) DO NOTHING
            """), ct);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("e", encounter.Value);
        command.Parameters.AddWithValue("p", patient.Value);
        command.Parameters.AddWithValue("d", serviceDate);
        command.Parameters.AddWithValue("o", owner);
        command.Parameters.AddWithValue("vk", Guid.NewGuid());
        command.Parameters.AddWithValue("mk", Guid.NewGuid());
        return await command.ExecuteNonQueryAsync(ct) == 1 ? id : null;
    }

    /// <summary>終わりのない仕事（並びは見つけた時刻・IDの順）。</summary>
    public async Task<IReadOnlyList<AutoSendJob>> OpenJobsAsync(CancellationToken ct)
    {
        await using var command = await CommandAsync(new NpgsqlCommand($"""
            SELECT {JobColumns}
            FROM billing_link.auto_send_request q
            LEFT JOIN billing_link.auto_send_outcome o ON o.tenant_id = q.tenant_id AND o.request_id = q.id
            WHERE q.tenant_id = @t AND o.request_id IS NULL
            ORDER BY q.detected_at, q.id
            """), ct);
        return await ReadJobsAsync(command, ct);
    }

    /// <summary>受付の集まりの仕事と終わり（状態の表示。9節）。</summary>
    public async Task<IReadOnlyList<AutoSendJob>> JobsOfEncountersAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken ct)
    {
        if (encounters.Count == 0)
        {
            return [];
        }

        await using var command = await CommandAsync(new NpgsqlCommand($"""
            SELECT {JobColumns}
            FROM billing_link.auto_send_request q
            LEFT JOIN billing_link.auto_send_outcome o ON o.tenant_id = q.tenant_id AND o.request_id = q.id
            WHERE q.tenant_id = @t AND q.encounter_id = ANY(@e)
            """), ct);
        command.Parameters.AddWithValue("e", encounters.Select(e => e.Value).ToArray());
        return await ReadJobsAsync(command, ct);
    }

    private static async Task<IReadOnlyList<AutoSendJob>> ReadJobsAsync(NpgsqlCommand command, CancellationToken ct)
    {
        var rows = new List<AutoSendJob>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new AutoSendJob(
                reader.GetGuid(0), EncounterId.From(reader.GetGuid(1)), PatientId.From(reader.GetGuid(2)), reader.GetFieldValue<DateOnly>(3), reader.GetGuid(4),
                reader.GetGuid(5), reader.GetFieldValue<DateTimeOffset>(6), reader.IsDBNull(7) ? null : reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9)));
        }

        return rows;
    }

    /// <summary>仕事を進めるための受付の事実（8.3 の3。ロックなしの読み。手順の中心がロックの後に確かめ直す）。</summary>
    public async Task<AutoSendFacts> FactsAsync(EncounterId encounter, CancellationToken ct)
    {
        await using var command = await CommandAsync(new NpgsqlCommand("""
            SELECT (SELECT idempotency_key FROM billing_link.submission WHERE tenant_id = @t AND encounter_id = @e AND kind = 'medical_data' AND generation = 1),
                   EXISTS (SELECT 1 FROM billing_link.visit_link WHERE tenant_id = @t AND encounter_id = @e),
                   EXISTS (SELECT 1 FROM billing_link.submission WHERE tenant_id = @t AND encounter_id = @e AND kind = 'visit_registration' AND generation = 1)
            """), ct);
        command.Parameters.AddWithValue("e", encounter.Value);
        await using var reader = await command.ExecuteReaderAsync(ct);
        _ = await reader.ReadAsync(ct);
        return new AutoSendFacts(reader.IsDBNull(0) ? null : reader.GetGuid(0), reader.GetBoolean(1), reader.GetBoolean(2));
    }

    /// <summary>仕事の終わりを足す（8.4）。既に終わりがあれば足さない（仕事ごとに終わりは1つ）。</summary>
    public async Task InsertOutcomeAsync(Guid job, string outcome, string? blockedCode, string? blockedKind, CancellationToken ct)
    {
        await using var command = await CommandAsync(new NpgsqlCommand("""
            INSERT INTO billing_link.auto_send_outcome (tenant_id, request_id, outcome, blocked_code, blocked_kind)
            VALUES (@t, @j, @o, @c, @k) ON CONFLICT DO NOTHING
            """), ct);
        command.Parameters.AddWithValue("j", job);
        command.Parameters.AddWithValue("o", outcome);
        command.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Text) { Value = blockedCode is { } c ? c : DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("k", NpgsqlDbType.Text) { Value = blockedKind is { } k ? k : DBNull.Value });
        await command.ExecuteNonQueryAsync(ct);
    }
}
