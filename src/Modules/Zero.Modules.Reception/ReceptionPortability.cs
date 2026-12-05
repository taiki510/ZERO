using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Patients;

namespace Zero.Modules.Reception;

/// <summary>書き出し・取り込みの登録（運用者の手順が組み立てる。docs/specs/tenant-export.md 3節）。</summary>
public static class ReceptionPortability
{
    /// <summary>受付の部分と、受付の確かめの口を登録する。AddZeroKernel・AddAccessPortability・AddPatientsPortability の後に呼ぶ。</summary>
    public static IServiceCollection AddReceptionPortability(this IServiceCollection services)
    {
        services.AddScoped<ITenantPortableSection, ReceptionPortableSection>();
        services.AddScoped<IPortableEncounterCheck, PortableEncounterCheck>();
        return services;
    }
}

/// <summary>取り込みで記録が確かめる、受付の事実（tenant-export.md 3.3節の (A)(B)）。</summary>
public sealed record PortableEncounterFacts(PatientId Patient, DateOnly ServiceDate, bool Cancelled);

/// <summary>取り込みの中で、他のモジュールの行の受付を確かめる公開の口（ADR-0016）。Reception の取り込みの後に呼ぶ。</summary>
public interface IPortableEncounterCheck
{
    /// <summary>いまの医療機関の受付の事実。見えない受付（存在しない・別の医療機関）は結果に含めない。</summary>
    Task<IReadOnlyDictionary<EncounterId, PortableEncounterFacts>> GetAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken);
}

internal sealed class PortableEncounterCheck(IUnitOfWork unitOfWork, ITenantContext tenantContext) : IPortableEncounterCheck
{
    public async Task<IReadOnlyDictionary<EncounterId, PortableEncounterFacts>> GetAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encounters);
        var result = new Dictionary<EncounterId, PortableEncounterFacts>();
        await using var command = PortableSql.Command(unitOfWork, tenantContext, """
            SELECT e.id, e.patient_id, e.service_date, s.status FROM reception.encounter e
            JOIN reception.encounter_state s ON s.tenant_id = e.tenant_id AND s.encounter_id = e.id
            WHERE e.id = ANY (@ids)
            """);
        command.Parameters.AddWithValue("ids", encounters.Select(e => e.Value).Distinct().ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result[new EncounterId(reader.GetGuid(0))] = new PortableEncounterFacts(
                new PatientId(reader.GetGuid(1)), reader.GetFieldValue<DateOnly>(2), reader.GetString(3) == EncounterStatusCodes.Cancelled);
        }

        return result;
    }
}

/// <summary>
/// 受付（tenant-export.md 4.2節・5.3節）。受付のいまの状態（encounter_state）と、同じ患者・同じ日のロックの行（patient_day）は書き出さず、
/// 状態の遷移の履歴と受付から、決まった規則で作り直す（4.2節、ADR-0028 の決定6）。
/// </summary>
internal sealed class ReceptionPortableSection(IUnitOfWork unitOfWork, ITenantContext tenantContext, IPortableStaffCheck staffCheck, IPortablePatientCheck patientCheck)
    : ITenantPortableSection
{
    internal static readonly PortableItemType Department = new("reception.department", "reception/department.ndjson", ["id", "code", "name", "displayOrder", "active"]);

    internal static readonly PortableItemType Encounter = new("reception.encounter", "reception/encounter.ndjson",
    [
        "id", "patientId", "serviceDate", "acceptedAt", "acceptedBy", "departmentId", "attendingPhysician", "visitKind", "sameDayReason",
        "identityLinkAcknowledged", "createRequestId",
    ]);

    internal static readonly PortableItemType StatusChange = new("reception.encounter_status_change", "reception/encounter_status_change.ndjson",
        ["id", "encounterId", "sequence", "fromStatus", "toStatus", "cause", "reason", "sourceId", "changedAt", "changedBy"]);

    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    /// <summary>
    /// 通常の書き込みが作る遷移（前の状態、次の状態、きっかけ）の一覧（visit-flow.md 5節、EncounterStore・ReceptionEndpoints）。
    /// これ以外の遷移の並びは、通常の書き込みでは作れないので拒む。
    /// </summary>
    private static readonly HashSet<(string? From, string To, string Cause)> Transitions =
    [
        (null, EncounterStatusCodes.Accepted, Causes.Accepted),
        (EncounterStatusCodes.Accepted, EncounterStatusCodes.InExamination, Causes.ExaminationStarted),
        (EncounterStatusCodes.Accepted, EncounterStatusCodes.ExaminationFinished, Causes.RecordFinalized),
        (EncounterStatusCodes.InExamination, EncounterStatusCodes.ExaminationFinished, Causes.RecordFinalized),
        (EncounterStatusCodes.ExaminationFinished, EncounterStatusCodes.AwaitingBilling, Causes.BillingSubmitted),
        (EncounterStatusCodes.Accepted, EncounterStatusCodes.Cancelled, Causes.Cancelled),
        (EncounterStatusCodes.InExamination, EncounterStatusCodes.Cancelled, Causes.Cancelled),
    ];

    public string Section => "reception";

    public IReadOnlyList<PortableItemType> ItemTypes { get; } = [Department, Encounter, StatusChange];

    public async Task ExportAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, Department,
            "SELECT id, code, name, display_order, active FROM reception.department WHERE tenant_id = @tenant ORDER BY id", cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, Encounter, """
            SELECT id, patient_id, service_date, accepted_at, accepted_by, department_id, attending_physician, visit_kind, same_day_reason,
                   identity_link_acknowledged, create_request_id
            FROM reception.encounter WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, StatusChange, """
            SELECT id, encounter_id, sequence, from_status, to_status, cause, reason, source_id, changed_at, changed_by
            FROM reception.encounter_status_change WHERE tenant_id = @tenant ORDER BY encounter_id, sequence
            """, cancellationToken);
    }

    public Task ValidateAsync(IPortableReader reader, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task ImportAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var staffUses = new List<(PortableRow Row, string Field, PortableStaffUse Use)>();
        var departments = reader.Rows(Department).Select(d => d.Id<DepartmentId>("id")).ToHashSet();

        var encounters = new Dictionary<EncounterId, (PortableRow Row, PatientId Patient, DateOnly ServiceDate)>();
        foreach (var row in reader.Rows(Encounter))
        {
            var id = row.Id<EncounterId>("id");
            var acceptedAt = row.Timestamp("acceptedAt");
            var serviceDate = row.Date("serviceDate");
            if (!departments.Contains(row.Id<DepartmentId>("departmentId")))
            {
                throw row.Violation("departmentId", "reference.missing");
            }

            // 診療日は、受け付けた時刻の Asia/Tokyo の日付（EncounterStore.ClockAsync。同じトランザクションの now() から決まる）。
            if (DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(acceptedAt, Tokyo)) != serviceDate)
            {
                throw row.Violation("serviceDate", "reception.service_date_mismatch");
            }

            if (!encounters.TryAdd(id, (row, row.Id<PatientId>("patientId"), serviceDate)))
            {
                throw row.Violation("id", "value.duplicate");
            }

            var at = new DateTimeOffset(acceptedAt, TimeSpan.Zero);
            staffUses.Add((row, "acceptedBy", new PortableStaffUse(row.Id<StaffId>("acceptedBy"), at, Operation.AppointmentManage)));
            // 担当医は、受け付けた時点で医師の職種の職員（IStaffDirectory.IsActivePhysicianAsync の、時点での確かめ）。
            staffUses.Add((row, "attendingPhysician", new PortableStaffUse(row.Id<StaffId>("attendingPhysician"), at, Operation.PhysicianRecordWrite)));
        }

        // 受付の患者が、いまの医療機関の患者として実在する（3.3節の (A)。別の医療機関の患者は、行単位のセキュリティで見えず「いない」）。
        var missing = await patientCheck.FindMissingAsync(encounters.Values.Select(e => e.Patient).ToList(), cancellationToken);
        if (encounters.Values.FirstOrDefault(e => missing.Contains(e.Patient)) is { Row: not null } orphan)
        {
            throw orphan.Row.Violation("patientId", "reference.missing");
        }

        // 状態の遷移の履歴：受付ごとに番号が1から欠けずに続き、通常の書き込みが作る遷移だけでできている。
        var changes = reader.Rows(StatusChange)
            .Select(r => (Row: r, Encounter: r.Id<EncounterId>("encounterId"), Sequence: r.Number32("sequence")))
            .ToList();
        foreach (var change in changes.Where(c => !encounters.ContainsKey(c.Encounter)))
        {
            throw change.Row.Violation("encounterId", "reference.missing");
        }

        var last = new Dictionary<EncounterId, (int Sequence, string Status, DateTime At)>();
        foreach (var group in changes.GroupBy(c => c.Encounter))
        {
            string? previous = null;
            var expected = 1;
            foreach (var (row, _, sequence) in group.OrderBy(c => c.Sequence))
            {
                var from = row.NullableText("fromStatus");
                var to = row.Text("toStatus");
                var cause = row.Text("cause");
                if (sequence != expected)
                {
                    throw row.Violation("sequence", "reception.status_sequence_broken");
                }

                if (from != previous || !Transitions.Contains((from, to, cause)))
                {
                    throw row.Violation("toStatus", "reception.transition_not_allowed");
                }

                var at = row.Timestamp("changedAt");
                var operation = cause switch
                {
                    Causes.ExaminationStarted or Causes.RecordFinalized => Operation.PhysicianRecordWrite,
                    Causes.Accepted or Causes.Cancelled => Operation.AppointmentManage,
                    _ => null, // 会計連携へ送った遷移：会計連携は v1 の範囲外（4.2節）。職員の実在だけを確かめる
                };
                staffUses.Add((row, "changedBy", new PortableStaffUse(row.Id<StaffId>("changedBy"), new DateTimeOffset(at, TimeSpan.Zero), operation)));
                previous = to;
                expected++;
                last[group.Key] = (sequence, to, at);
            }
        }

        if (encounters.Keys.FirstOrDefault(e => !last.ContainsKey(e)) is var withoutHistory && withoutHistory != default)
        {
            throw encounters[withoutHistory].Row.Violation("id", "reception.status_history_missing");
        }

        await staffCheck.RequireAllAsync(staffUses, cancellationToken);

        foreach (var row in reader.Rows(Department))
        {
            await Exec("INSERT INTO reception.department (id, tenant_id, code, name, display_order, active) VALUES (@id, @tenant, @code, @name, @order, @active)",
                cancellationToken, ("id", row.Id<DepartmentId>("id").Value), ("code", row.Text("code")), ("name", row.Text("name")),
                ("order", row.Number32("displayOrder")), ("active", row.Bool("active")));
        }

        foreach (var (id, e) in encounters)
        {
            var row = e.Row;
            await Exec("""
                INSERT INTO reception.encounter
                  (id, tenant_id, patient_id, service_date, accepted_at, accepted_by, department_id, attending_physician, visit_kind, same_day_reason,
                   identity_link_acknowledged, create_request_id)
                VALUES (@id, @tenant, @patient, @date, @at, @by, @department, @physician, @kind, @reason, @ack, @request)
                """, cancellationToken, ("id", id.Value), ("patient", e.Patient.Value), ("date", e.ServiceDate), ("at", row.Timestamp("acceptedAt")),
                ("by", row.Id<StaffId>("acceptedBy").Value), ("department", row.Id<DepartmentId>("departmentId").Value),
                ("physician", row.Id<StaffId>("attendingPhysician").Value), ("kind", row.Text("visitKind")), ("reason", row.NullableText("sameDayReason")),
                ("ack", row.Bool("identityLinkAcknowledged")), ("request", row.Uuid("createRequestId")));
        }

        foreach (var (row, encounter, sequence) in changes)
        {
            await Exec("""
                INSERT INTO reception.encounter_status_change (id, tenant_id, encounter_id, sequence, from_status, to_status, cause, reason, source_id, changed_at, changed_by)
                VALUES (@id, @tenant, @encounter, @sequence, @from, @to, @cause, @reason, @source, @at, @by)
                """, cancellationToken, ("id", row.Uuid("id")), ("encounter", encounter.Value), ("sequence", sequence), ("from", row.NullableText("fromStatus")),
                ("to", row.Text("toStatus")), ("cause", row.Text("cause")), ("reason", row.NullableText("reason")), ("source", row.NullableUuid("sourceId")),
                ("at", row.Timestamp("changedAt")), ("by", row.Id<StaffId>("changedBy").Value));
        }

        // 作り直す（4.2節）：いまの状態 ＝ 遷移の番号が最大の行。同じ患者・同じ日の件数 ＝ 受付の件数（取り消した受付も含む）。
        foreach (var (encounter, state) in last)
        {
            await Exec("INSERT INTO reception.encounter_state (tenant_id, encounter_id, status, last_sequence, updated_at) VALUES (@tenant, @encounter, @status, @sequence, @at)",
                cancellationToken, ("encounter", encounter.Value), ("status", state.Status), ("sequence", state.Sequence), ("at", state.At));
        }

        foreach (var day in encounters.Values.GroupBy(e => (e.Patient, e.ServiceDate)))
        {
            await Exec("INSERT INTO reception.patient_day (tenant_id, patient_id, service_date, encounter_count) VALUES (@tenant, @patient, @date, @count)",
                cancellationToken, ("patient", day.Key.Patient.Value), ("date", day.Key.ServiceDate), ("count", day.Count()));
        }
    }

    private Task Exec(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters) =>
        PortableSql.ExecuteAsync(unitOfWork, tenantContext, sql, cancellationToken, parameters);
}
