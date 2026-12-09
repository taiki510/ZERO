using Npgsql;
using NpgsqlTypes;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;
using Zero.Kernel.Tenancy;

namespace Zero.Modules.BillingLink;

/// <summary>ZERO の側の受付の、台帳と結び付けから読んだ値（状態と取消は別に足す）。</summary>
internal sealed record ReconLedgerRow(
    EncounterId Encounter, PatientId Patient, Guid? SubmissionId, string? SubmissionNumber, string? SubmissionDepartment, string? PhysicianCode, TimeOnly? VisitTime,
    Guid? LinkId, string? LinkRef, string? LinkOwner, string? LinkNumber, string? LinkDepartment, string? LastUnknownCause)
{
    public override string ToString() => "ReconLedgerRow(***)";
}

/// <summary>中途データの最大の世代の送信の、照会の鍵と、受理・一致した照会で分かった相手の識別子。</summary>
internal sealed record ReconMedicalKey(Guid SubmissionId, string Number, string Department, string? Reference)
{
    public override string ToString() => "ReconMedicalKey(***)";
}

/// <summary>照合の実行の行（reconciliation_run）。</summary>
internal sealed record ReconRun(Guid Id, DateOnly ServiceDate, string Owner, string Outcome, string? UnknownCause, int ItemCount, DateTimeOffset ReconciledAt, StaffId? ReconciledBy)
{
    /// <summary>実行した主体（staff・scheduled。billing-automation.md 10.2）。</summary>
    public string Initiator { get; init; } = BillingActorKinds.Staff;
}

/// <summary>
/// 照合の表（billing_link.reconciliation_run・reconciliation_item。docs/specs/billing-link-m3.md 13.2）と、照合が読む台帳の読み。
/// どれも作業の単位のトランザクションの中で動き、行単位のセキュリティに加えて医療機関の条件を明示する。表は追記だけ（UPDATE・DELETE をしない）。
/// </summary>
internal sealed class ReconciliationStore(IUnitOfWork unitOfWork, ITenantContext tenant)
{
    private async Task<NpgsqlCommand> CommandAsync(string sql, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        // CA2100 抑制の理由：sql の呼び出し元は、このクラスの定数だけ（CommandAsync( を grep で確認）。値はパラメータで渡す。
#pragma warning disable CA2100
        var command = new NpgsqlCommand(sql, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
#pragma warning restore CA2100
        command.Parameters.AddWithValue("t", tenant.Required.Value);
        return command;
    }

    /// <summary>
    /// その日の ZERO の側の受付：その日の来院の送信（どの状態でも）か受付の結び付け（どの持ち主でも）がある受付。
    /// 来院の送信の最後の試行の不明の原因も読む（encounter_already_linked の印。6.2）。
    /// </summary>
    public async Task<IReadOnlyList<ReconLedgerRow>> ReadLedgerAsync(DateOnly serviceDate, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            WITH enc AS (
              SELECT encounter_id FROM billing_link.submission WHERE tenant_id = @t AND service_date = @d AND kind = 'visit_registration'
              UNION
              SELECT encounter_id FROM billing_link.visit_link WHERE tenant_id = @t AND service_date = @d
            )
            SELECT e.encounter_id, coalesce(v.patient_id, s.patient_id), s.id, s.external_patient_number, s.department_code, s.physician_code, s.visit_time,
                   v.id, v.external_visit_ref, v.owner, v.external_patient_number, v.receipt_department_code,
                   (SELECT r.unknown_cause FROM billing_link.submission_attempt a
                    JOIN billing_link.submission_attempt_result r ON r.tenant_id = a.tenant_id AND r.attempt_id = a.id
                    WHERE a.tenant_id = @t AND a.submission_id = s.id ORDER BY a.attempt_number DESC LIMIT 1)
            FROM enc e
            LEFT JOIN billing_link.submission s ON s.tenant_id = @t AND s.encounter_id = e.encounter_id AND s.kind = 'visit_registration' AND s.generation = 1
            LEFT JOIN billing_link.visit_link v ON v.tenant_id = @t AND v.encounter_id = e.encounter_id
            """, ct);
        command.Parameters.AddWithValue("d", serviceDate);
        var rows = new List<ReconLedgerRow>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new ReconLedgerRow(
                EncounterId.From(reader.GetGuid(0)), PatientId.From(reader.GetGuid(1)), NullableGuid(reader, 2), NullableString(reader, 3), NullableString(reader, 4),
                NullableString(reader, 5), reader.IsDBNull(6) ? null : reader.GetFieldValue<TimeOnly>(6), NullableGuid(reader, 7), NullableString(reader, 8),
                NullableString(reader, 9), NullableString(reader, 10), NullableString(reader, 11), NullableString(reader, 12)));
        }

        return rows;
    }

    /// <summary>中途データの送信（最大の世代）の照会の鍵と、受理・一致した照会で分かった相手の識別子（最も新しいもの）。</summary>
    public async Task<IReadOnlyDictionary<Guid, ReconMedicalKey>> ReadMedicalKeysAsync(IReadOnlyCollection<Guid> submissions, CancellationToken ct)
    {
        var result = new Dictionary<Guid, ReconMedicalKey>();
        if (submissions.Count == 0)
        {
            return result;
        }

        await using var command = await CommandAsync("""
            SELECT s.id, s.external_patient_number, s.department_code,
                   (SELECT r.external_data_ref FROM billing_link.submission_attempt a
                    JOIN billing_link.submission_attempt_result r ON r.tenant_id = a.tenant_id AND r.attempt_id = a.id
                    WHERE a.tenant_id = @t AND a.submission_id = s.id AND r.outcome IN ('accepted','accepted_with_warning','found')
                      AND r.external_data_ref IS NOT NULL
                    ORDER BY a.attempt_number DESC LIMIT 1)
            FROM billing_link.submission s WHERE s.tenant_id = @t AND s.id = ANY(@s) AND s.kind = 'medical_data'
            """, ct);
        command.Parameters.AddWithValue("s", submissions.ToArray());
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result[reader.GetGuid(0)] = new ReconMedicalKey(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), NullableString(reader, 3));
        }

        return result;
    }

    /// <summary>照合の実行と行を足す（同じトランザクション）。照合した時刻は DB の時計。返すのは足した実行の行。</summary>
    public async Task<ReconRun> InsertAsync(DateOnly serviceDate, string owner, string outcome, string? unknownCause, IReadOnlyList<ReconItem> items, BillingActor by, CancellationToken ct)
    {
        var id = Guid.CreateVersion7();
        DateTimeOffset at;
        await using (var command = await CommandAsync("""
            INSERT INTO billing_link.reconciliation_run (id, tenant_id, service_date, owner, outcome, unknown_cause, item_count, reconciled_by, initiator)
            VALUES (@id, @t, @d, @o, @r, @c, @n, @by, @initiator)
            RETURNING reconciled_at
            """, ct))
        {
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("d", serviceDate);
            command.Parameters.AddWithValue("o", owner);
            command.Parameters.AddWithValue("r", outcome);
            command.Parameters.Add(new NpgsqlParameter<string?>("c", unknownCause) { NpgsqlDbType = NpgsqlDbType.Text });
            command.Parameters.AddWithValue("n", items.Count);
            command.Parameters.Add(new NpgsqlParameter("by", NpgsqlDbType.Uuid) { Value = by.DbStaff });
            command.Parameters.AddWithValue("initiator", by.Kind);
            await using var reader = await command.ExecuteReaderAsync(ct);
            _ = await reader.ReadAsync(ct);
            at = reader.GetFieldValue<DateTimeOffset>(0);
        }

        foreach (var item in items)
        {
            await using var command = await CommandAsync("""
                INSERT INTO billing_link.reconciliation_item (id, tenant_id, run_id, seq, kind, encounter_id, patient_id, submission_id, visit_link_id, external_visit_ref,
                  zero_visit_state, zero_encounter_cancelled, reasons, owner_split_sign, encounter_already_linked_unknown, receipt_patient_number, receipt_department_code,
                  receipt_physician_code, receipt_visit_time, related_encounter_id)
                VALUES (@id, @t, @run, @seq, @kind, @e, @p, @s, @l, @ref, @zs, @zc, @reasons, @split, @eal, @rn, @rd, @rp, @rt, @rel)
                """, ct);
            command.Parameters.AddWithValue("id", Guid.CreateVersion7());
            command.Parameters.AddWithValue("run", id);
            command.Parameters.AddWithValue("seq", item.Seq);
            command.Parameters.AddWithValue("kind", item.Kind);
            command.Parameters.Add(Uuid("e", item.Encounter?.Value));
            command.Parameters.Add(Uuid("p", item.Patient?.Value));
            command.Parameters.Add(Uuid("s", item.SubmissionId));
            command.Parameters.Add(Uuid("l", item.LinkId));
            command.Parameters.Add(Text("ref", item.ExternalVisitRef));
            command.Parameters.Add(Text("zs", item.ZeroVisitState));
            command.Parameters.AddWithValue("zc", item.ZeroEncounterCancelled);
            command.Parameters.AddWithValue("reasons", item.Reasons.ToArray());
            command.Parameters.AddWithValue("split", item.OwnerSplitSign);
            command.Parameters.AddWithValue("eal", item.EncounterAlreadyLinkedUnknown);
            command.Parameters.Add(Text("rn", item.ReceiptPatientNumber));
            command.Parameters.Add(Text("rd", item.ReceiptDepartmentCode));
            command.Parameters.Add(Text("rp", item.ReceiptPhysicianCode));
            command.Parameters.Add(new NpgsqlParameter("rt", NpgsqlDbType.Time) { Value = item.ReceiptVisitTime is { } t ? t : DBNull.Value });
            command.Parameters.Add(Uuid("rel", item.RelatedEncounter?.Value));
            await command.ExecuteNonQueryAsync(ct);
        }

        return new ReconRun(id, serviceDate, owner, outcome, unknownCause, items.Count, at, by.Staff) { Initiator = by.Kind };
    }

    /// <summary>照合の実行と行（なければ null。別の医療機関の実行は行単位のセキュリティと医療機関の条件で見えない）。</summary>
    public async Task<(ReconRun Run, IReadOnlyList<ReconItem> Items)?> ReadAsync(Guid runId, CancellationToken ct)
    {
        ReconRun run;
        await using (var command = await CommandAsync("""
            SELECT id, service_date, owner, outcome, unknown_cause, item_count, reconciled_at, reconciled_by, initiator
            FROM billing_link.reconciliation_run WHERE tenant_id = @t AND id = @id
            """, ct))
        {
            command.Parameters.AddWithValue("id", runId);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                return null;
            }

            run = new ReconRun(reader.GetGuid(0), reader.GetFieldValue<DateOnly>(1), reader.GetString(2), reader.GetString(3), NullableString(reader, 4), reader.GetInt32(5),
                reader.GetFieldValue<DateTimeOffset>(6), NullableGuid(reader, 7) is { } by ? StaffId.From(by) : null) { Initiator = reader.GetString(8) };
        }

        var items = new List<ReconItem>();
        await using (var command = await CommandAsync("""
            SELECT seq, kind, encounter_id, patient_id, submission_id, visit_link_id, external_visit_ref, zero_visit_state, zero_encounter_cancelled, reasons,
                   owner_split_sign, encounter_already_linked_unknown, receipt_patient_number, receipt_department_code, receipt_physician_code, receipt_visit_time,
                   related_encounter_id
            FROM billing_link.reconciliation_item WHERE tenant_id = @t AND run_id = @id ORDER BY seq
            """, ct))
        {
            command.Parameters.AddWithValue("id", runId);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                items.Add(new ReconItem(
                    reader.GetInt32(0), reader.GetString(1), NullableGuid(reader, 2) is { } e ? EncounterId.From(e) : null,
                    NullableGuid(reader, 3) is { } p ? PatientId.From(p) : null, NullableGuid(reader, 4), NullableGuid(reader, 5), NullableString(reader, 6),
                    NullableString(reader, 7), reader.GetBoolean(8), reader.GetFieldValue<string[]>(9), reader.GetBoolean(10), reader.GetBoolean(11),
                    NullableString(reader, 12), NullableString(reader, 13), NullableString(reader, 14), reader.IsDBNull(15) ? null : reader.GetFieldValue<TimeOnly>(15),
                    NullableGuid(reader, 16) is { } rel ? EncounterId.From(rel) : null));
            }
        }

        return (run, items);
    }

    /// <summary>その日の定時の照合の実行（billing-automation.md 10.1 の2）：件数、completed があるか、最後の実行の時刻。</summary>
    public async Task<(int Count, bool Completed, DateTimeOffset? LastAt)> ScheduledRunsAsync(DateOnly serviceDate, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            SELECT count(*)::int, coalesce(bool_or(outcome = 'completed'), false), max(reconciled_at)
            FROM billing_link.reconciliation_run WHERE tenant_id = @t AND service_date = @d AND initiator = 'scheduled'
            """, ct);
        command.Parameters.AddWithValue("d", serviceDate);
        await using var reader = await command.ExecuteReaderAsync(ct);
        _ = await reader.ReadAsync(ct);
        return (reader.GetInt32(0), reader.GetBoolean(1), reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2));
    }

    private static NpgsqlParameter Uuid(string name, Guid? value) => new(name, NpgsqlDbType.Uuid) { Value = value is { } v ? v : DBNull.Value };

    private static NpgsqlParameter Text(string name, string? value) => new(name, NpgsqlDbType.Text) { Value = value is { } v ? v : DBNull.Value };

    private static string? NullableString(NpgsqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static Guid? NullableGuid(NpgsqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetGuid(ordinal);
}
