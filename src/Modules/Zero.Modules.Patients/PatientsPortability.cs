using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;

namespace Zero.Modules.Patients;

/// <summary>書き出し・取り込みの登録（運用者の手順が組み立てる。docs/specs/tenant-export.md 3節）。</summary>
public static class PatientsPortability
{
    /// <summary>患者の部分と、患者の実在・基本情報の版の確かめの口を登録する。AddZeroKernel・AddAccessPortability の後に呼ぶ。</summary>
    public static IServiceCollection AddPatientsPortability(this IServiceCollection services)
    {
        services.AddScoped<ITenantPortableSection, PatientsPortableSection>();
        services.AddScoped<IPortablePatientCheck, PortablePatientCheck>();
        services.AddScoped<IPortableInsuranceCheck, PortableInsuranceCheck>();
        return services;
    }
}

/// <summary>記録の版が指す、確定した時点の患者の基本情報の版の確かめの結果（tenant-export.md 3.3節の (A)）。</summary>
public enum PortableDemographicsCheckResult
{
    Ok,

    /// <summary>その患者にその版がない（別の患者の版の番号、別の医療機関の患者を含む）。</summary>
    Missing,

    /// <summary>その版は、確定の時点より後に記録された（確定した時点の版でない）。</summary>
    RecordedAfter,
}

/// <summary>取り込みの中で、他のモジュールの行の患者を確かめる公開の口（tenant-export.md 3.3節の (A)、ADR-0016）。Patients の取り込みの後に呼ぶ。</summary>
public interface IPortablePatientCheck
{
    /// <summary>いまの医療機関にいない患者（行単位のセキュリティにより、別の医療機関の患者も「いない」）。</summary>
    Task<IReadOnlySet<PatientId>> FindMissingAsync(IReadOnlyCollection<PatientId> patients, CancellationToken cancellationToken);

    /// <summary>（患者、基本情報の版、確定の日時）ごとの結果（同じ順）。</summary>
    Task<IReadOnlyList<PortableDemographicsCheckResult>> CheckDemographicsAsync(
        IReadOnlyList<(PatientId Patient, int Version, DateTimeOffset At)> references, CancellationToken cancellationToken);

    /// <summary>
    /// （患者、基本情報の版の番号）ごとの照合の情報（患者番号・カナ・生年月日・性別。<see cref="PatientMatchIdentity"/> と同じ形。tenant-export.md 20.3）。
    /// 検査結果の結び付けの照らし直し（20.5 の (L)）が、結び付けの時点の版に対して使う。行単位のセキュリティの内側で、いまの医療機関の中だけを引き、
    /// 見えない患者・版（存在しない・別の医療機関の患者）は結果に入れない。
    /// </summary>
    Task<IReadOnlyDictionary<(PatientId Patient, int Version), PatientMatchIdentity>> GetMatchIdentitiesAsync(
        IReadOnlyCollection<(PatientId Patient, int Version)> references, CancellationToken cancellationToken);
}

internal sealed class PortablePatientCheck(IUnitOfWork unitOfWork, ITenantContext tenantContext) : IPortablePatientCheck
{
    public async Task<IReadOnlySet<PatientId>> FindMissingAsync(IReadOnlyCollection<PatientId> patients, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patients);
        var found = new HashSet<Guid>();
        await using (var command = PortableSql.Command(unitOfWork, tenantContext, "SELECT id FROM patients.patient WHERE id = ANY (@ids)"))
        {
            command.Parameters.AddWithValue("ids", patients.Select(p => p.Value).Distinct().ToArray());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                found.Add(reader.GetGuid(0));
            }
        }

        return patients.Where(p => !found.Contains(p.Value)).ToHashSet();
    }

    public async Task<IReadOnlyList<PortableDemographicsCheckResult>> CheckDemographicsAsync(
        IReadOnlyList<(PatientId Patient, int Version, DateTimeOffset At)> references, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(references);
        var recorded = new Dictionary<(Guid, int), DateTime>();
        await using (var command = PortableSql.Command(unitOfWork, tenantContext, "SELECT patient_id, version, recorded_at FROM patients.demographics_version WHERE patient_id = ANY (@ids)"))
        {
            command.Parameters.AddWithValue("ids", references.Select(r => r.Patient.Value).Distinct().ToArray());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                recorded[(reader.GetGuid(0), reader.GetInt32(1))] = reader.GetFieldValue<DateTime>(2);
            }
        }

        return references.Select(r =>
            !recorded.TryGetValue((r.Patient.Value, r.Version), out var at) ? PortableDemographicsCheckResult.Missing
            : at > r.At.UtcDateTime ? PortableDemographicsCheckResult.RecordedAfter
            : PortableDemographicsCheckResult.Ok).ToList();
    }

    public async Task<IReadOnlyDictionary<(PatientId Patient, int Version), PatientMatchIdentity>> GetMatchIdentitiesAsync(
        IReadOnlyCollection<(PatientId Patient, int Version)> references, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(references);
        var result = new Dictionary<(PatientId, int), PatientMatchIdentity>();
        var wanted = references.ToHashSet();
        if (wanted.Count == 0)
        {
            return result;
        }

        // 患者の ID だけで引かず、いまの医療機関（@tenant）の中だけを引く。行単位のセキュリティも別の医療機関の行を見せない（二重の守り）。
        await using var command = PortableSql.Command(unitOfWork, tenantContext, """
            SELECT p.id, p.patient_number, v.version, v.name, v.name_kana, v.birth_date, v.sex, v.id
            FROM patients.patient p
            JOIN patients.demographics_version v ON v.tenant_id = p.tenant_id AND v.patient_id = p.id
            WHERE p.tenant_id = @tenant AND p.id = ANY (@ids)
            """);
        command.Parameters.AddWithValue("ids", wanted.Select(r => r.Patient.Value).Distinct().ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var key = (PatientId.From(reader.GetGuid(0)), reader.GetInt32(2));
            if (wanted.Contains(key))
            {
                result[key] = new PatientMatchIdentity(key.Item1, new PatientNumber(reader.GetInt64(1)), reader.GetString(3), reader.GetString(4),
                    reader.GetFieldValue<DateOnly>(5), SexCodes.Parse(reader.GetString(6)), key.Item2, DemographicsVersionId.From(reader.GetGuid(7)));
            }
        }

        return result;
    }
}

/// <summary>
/// 患者（tenant-export.md 4.2節・5.3節）。IDと患者番号は書き出したまま入れ、振り直さない（2.2節）。
/// 検索用の鍵（name_kana_key）だけは、取り込み先の規則でカナから作り直す。
/// </summary>
internal sealed partial class PatientsPortableSection(IUnitOfWork unitOfWork, ITenantContext tenantContext, IPortableStaffCheck staffCheck, ImportClockTolerance tolerance) : ITenantPortableSection
{
    internal static readonly PortableItemType Patient = new("patients.patient", "patients/patient.ndjson",
        ["id", "patientNumber", "registrationRequestId", "duplicateCheck", "registeredAt", "registeredBy"]);

    internal static readonly PortableItemType Counter = new("patients.patient_number_counter", "patients/patient_number_counter.ndjson", ["lastBody"]);

    internal static readonly PortableItemType Demographics = new("patients.demographics_version", "patients/demographics_version.ndjson",
        ["id", "patientId", "version", "changeKind", "name", "nameKana", "birthDate", "sex", "postalCode", "address", "phone", "reason", "recordedAt", "recordedBy"]);

    internal static readonly PortableItemType Dismissed = new("patients.registration_dismissed_candidate", "patients/registration_dismissed_candidate.ndjson",
        ["patientId", "candidatePatientId"]);

    internal static readonly PortableItemType Acknowledgement = new("patients.correction_review_acknowledgement", "patients/correction_review_acknowledgement.ndjson",
        ["id", "patientId", "version", "acknowledgedAt", "acknowledgedBy"]);

    internal static readonly PortableItemType Link = new("patients.identity_link", "patients/identity_link.ndjson",
        ["id", "patientLow", "patientHigh", "generation", "reason", "createdAt", "createdBy"]);

    internal static readonly PortableItemType LinkRemoval = new("patients.identity_link_removal", "patients/identity_link_removal.ndjson",
        ["linkId", "reason", "removedAt", "removedBy"]);

    private const string RegisteredAsDistinct = "registered_as_distinct";
    private const string IdentityCorrection = "identity_correction";

    public string Section => "patients";

    public IReadOnlyList<PortableItemType> ItemTypes { get; } =
    [
        Patient, Counter, Demographics, Dismissed, Acknowledgement, Link, LinkRemoval, Insurance, InsuranceVersion, InsuranceVerification, InsuranceAcknowledgement,
        BackgroundEntry, AllergyVersion, MedicalHistoryVersion, OutsideMedicationVersion, BackgroundSectionEvent,
    ];

    public IReadOnlyList<PortableNotice> Notices => _notices;

    public async Task ExportAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        await Write(writer, Patient, "SELECT id, patient_number, registration_request_id, duplicate_check, registered_at, registered_by FROM patients.patient WHERE tenant_id = @tenant ORDER BY id", cancellationToken);
        await Write(writer, Counter, "SELECT last_body FROM patients.patient_number_counter WHERE tenant_id = @tenant", cancellationToken);
        await Write(writer, Demographics, """
            SELECT id, patient_id, version, change_kind, name, name_kana, birth_date, sex, postal_code, address, phone, reason, recorded_at, recorded_by
            FROM patients.demographics_version WHERE tenant_id = @tenant ORDER BY patient_id, version
            """, cancellationToken);
        await Write(writer, Dismissed, "SELECT patient_id, candidate_patient_id FROM patients.registration_dismissed_candidate WHERE tenant_id = @tenant ORDER BY patient_id, candidate_patient_id", cancellationToken);
        await Write(writer, Acknowledgement, "SELECT id, patient_id, version, acknowledged_at, acknowledged_by FROM patients.correction_review_acknowledgement WHERE tenant_id = @tenant ORDER BY patient_id, version", cancellationToken);
        await Write(writer, Link, "SELECT id, patient_low, patient_high, generation, reason, created_at, created_by FROM patients.identity_link WHERE tenant_id = @tenant ORDER BY id", cancellationToken);
        await Write(writer, LinkRemoval, "SELECT link_id, reason, removed_at, removed_by FROM patients.identity_link_removal WHERE tenant_id = @tenant ORDER BY link_id", cancellationToken);
        await ExportInsuranceAsync(writer, cancellationToken);
        await ExportBackgroundAsync(writer, cancellationToken);
    }

    public Task ValidateAsync(IPortableReader reader, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task ImportAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var staffUses = new List<(PortableRow Row, string Field, PortableStaffUse Use)>();

        var patients = new Dictionary<PatientId, (PortableRow Row, long Number, Guid RequestId, string DuplicateCheck, DateTime RegisteredAt, StaffId By)>();
        long largestBody = 0;
        foreach (var row in reader.Rows(Patient))
        {
            var id = row.Id<PatientId>("id");
            var number = row.Number("patientNumber");
            try
            {
                _ = new PatientNumber(number); // 検査用の数字を確かめる（6.2節の5。専用の型に読む）
            }
            catch (ArgumentOutOfRangeException)
            {
                throw row.Violation("patientNumber", "value.invalid_check_digit");
            }

            largestBody = Math.Max(largestBody, number / 10);
            var by = row.Id<StaffId>("registeredBy");
            var registeredAt = row.Timestamp("registeredAt");
            if (!patients.TryAdd(id, (row, number, row.Uuid("registrationRequestId"), row.Text("duplicateCheck"), registeredAt, by)))
            {
                throw row.Violation("id", "value.duplicate");
            }

            staffUses.Add((row, "registeredBy", new PortableStaffUse(by, At(registeredAt), Operation.PatientRegister)));
        }

        var counters = reader.Rows(Counter);
        if (counters.Count > 1)
        {
            throw counters[1].Violation("lastBody", "patients.counter_not_single");
        }

        var lastBody = Math.Max(counters.Count == 1 ? counters[0].Number("lastBody") : 0, largestBody);

        var versions = new List<(PortableRow Row, Guid Id, PatientId Patient, int Version, string Kind)>();
        foreach (var row in reader.Rows(Demographics))
        {
            var patient = RequirePatient(row, "patientId", patients);
            var version = row.Number32("version");
            var at = row.Timestamp("recordedAt");
            versions.Add((row, row.Uuid("id"), patient, version, row.Text("changeKind")));
            staffUses.Add((row, "recordedBy", new PortableStaffUse(row.Id<StaffId>("recordedBy"), At(at), Operation.PatientRegister)));
        }

        // 版は患者ごとに1から欠けずに続く（通常の書き込みは今の版の次の番号で足す）。版のない患者はいない（登録で版1を作る）。
        foreach (var (patient, _) in patients)
        {
            var numbers = versions.Where(v => v.Patient == patient).Select(v => v.Version).Order().ToList();
            if (numbers.Count == 0 || !numbers.SequenceEqual(Enumerable.Range(1, numbers.Count)))
            {
                throw patients[patient].Row.Violation("id", "patients.version_sequence_broken");
            }
        }

        foreach (var row in reader.Rows(Dismissed))
        {
            var patient = RequirePatient(row, "patientId", patients);
            RequirePatient(row, "candidatePatientId", patients);
            if (patients[patient].DuplicateCheck != RegisteredAsDistinct)
            {
                // 見せた候補は「別人として登録」したときだけ残る（patients.md）。
                throw row.Violation("patientId", "patients.dismissed_without_distinct_registration");
            }
        }

        foreach (var row in reader.Rows(Acknowledgement))
        {
            var patient = RequirePatient(row, "patientId", patients);
            var version = row.Number32("version");
            if (!versions.Any(v => v.Patient == patient && v.Version == version && v.Kind == IdentityCorrection))
            {
                throw row.Violation("version", "reference.missing");
            }

            staffUses.Add((row, "acknowledgedBy", new PortableStaffUse(row.Id<StaffId>("acknowledgedBy"), At(row.Timestamp("acknowledgedAt")), Operation.PatientRegister)));
        }

        var links = new Dictionary<Guid, (PatientId Low, PatientId High)>();
        foreach (var row in reader.Rows(Link))
        {
            var low = RequirePatient(row, "patientLow", patients);
            var high = RequirePatient(row, "patientHigh", patients);
            links[row.Uuid("id")] = (low, high);
            staffUses.Add((row, "createdBy", new PortableStaffUse(row.Id<StaffId>("createdBy"), At(row.Timestamp("createdAt")), Operation.PatientDuplicateFlag)));
        }

        foreach (var row in reader.Rows(LinkRemoval))
        {
            if (!links.ContainsKey(row.Uuid("linkId")))
            {
                throw row.Violation("linkId", "reference.missing");
            }

            staffUses.Add((row, "removedBy", new PortableStaffUse(row.Id<StaffId>("removedBy"), At(row.Timestamp("removedAt")), Operation.PatientDuplicateFlag)));
        }

        var insurance = ValidateInsurance(reader, patients.Keys.ToHashSet(), staffUses);
        var background = ValidateBackground(reader, patients.Keys.ToHashSet(), staffUses);

        await staffCheck.RequireAllAsync(staffUses, cancellationToken);

        foreach (var (id, p) in patients)
        {
            await Exec("""
                INSERT INTO patients.patient (id, tenant_id, patient_number, registration_request_id, duplicate_check, registered_at, registered_by)
                VALUES (@id, @tenant, @number, @request, @check, @at, @by)
                """, cancellationToken, ("id", id.Value), ("number", p.Number), ("request", p.RequestId), ("check", p.DuplicateCheck), ("at", p.RegisteredAt), ("by", p.By.Value));
        }

        if (lastBody > 0)
        {
            // 「書き出した値」と「取り込んだ患者番号の最大の本体」の大きいほう（4.2節。同じ患者番号を別の患者に振り直さない）。
            await Exec("INSERT INTO patients.patient_number_counter (tenant_id, last_body) VALUES (@tenant, @last)", cancellationToken, ("last", lastBody));
        }

        foreach (var v in versions)
        {
            var kana = v.Row.Text("nameKana");
            await Exec("""
                INSERT INTO patients.demographics_version
                  (id, tenant_id, patient_id, version, change_kind, name, name_kana, name_kana_key, birth_date, sex, postal_code, address, phone, reason, recorded_at, recorded_by)
                VALUES (@id, @tenant, @patient, @version, @kind, @name, @kana, @key, @birth, @sex, @postal, @address, @phone, @reason, @at, @by)
                """, cancellationToken,
                ("id", v.Id), ("patient", v.Patient.Value), ("version", v.Version), ("kind", v.Kind), ("name", v.Row.Text("name")), ("kana", kana),
                ("key", DemographicsInput.KanaKey(kana)), ("birth", v.Row.Date("birthDate")), ("sex", v.Row.Text("sex")), ("postal", v.Row.NullableText("postalCode")),
                ("address", v.Row.NullableText("address")), ("phone", v.Row.NullableText("phone")), ("reason", v.Row.NullableText("reason")),
                ("at", v.Row.Timestamp("recordedAt")), ("by", v.Row.Id<StaffId>("recordedBy").Value));
        }

        foreach (var row in reader.Rows(Dismissed))
        {
            await Exec("INSERT INTO patients.registration_dismissed_candidate (tenant_id, patient_id, candidate_patient_id) VALUES (@tenant, @patient, @candidate)",
                cancellationToken, ("patient", row.Id<PatientId>("patientId").Value), ("candidate", row.Id<PatientId>("candidatePatientId").Value));
        }

        foreach (var row in reader.Rows(Acknowledgement))
        {
            await Exec($"""
                INSERT INTO patients.correction_review_acknowledgement (id, tenant_id, patient_id, version, change_kind, acknowledged_at, acknowledged_by)
                VALUES (@id, @tenant, @patient, @version, '{IdentityCorrection}', @at, @by)
                """, cancellationToken, ("id", row.Uuid("id")), ("patient", row.Id<PatientId>("patientId").Value), ("version", row.Number32("version")),
                ("at", row.Timestamp("acknowledgedAt")), ("by", row.Id<StaffId>("acknowledgedBy").Value));
        }

        foreach (var row in reader.Rows(Link))
        {
            await Exec("""
                INSERT INTO patients.identity_link (id, tenant_id, patient_low, patient_high, generation, reason, created_at, created_by)
                VALUES (@id, @tenant, @low, @high, @generation, @reason, @at, @by)
                """, cancellationToken, ("id", row.Uuid("id")), ("low", row.Id<PatientId>("patientLow").Value), ("high", row.Id<PatientId>("patientHigh").Value),
                ("generation", row.Number32("generation")), ("reason", row.Text("reason")), ("at", row.Timestamp("createdAt")), ("by", row.Id<StaffId>("createdBy").Value));
        }

        foreach (var row in reader.Rows(LinkRemoval))
        {
            // 2人の患者は、外した印から入れる（書き出さない列。複合の外部キーで一致を DB が確かめる。4.2節）。
            var link = links[row.Uuid("linkId")];
            await Exec("""
                INSERT INTO patients.identity_link_removal (tenant_id, link_id, patient_low, patient_high, reason, removed_at, removed_by)
                VALUES (@tenant, @link, @low, @high, @reason, @at, @by)
                """, cancellationToken, ("link", row.Uuid("linkId")), ("low", link.Low.Value), ("high", link.High.Value), ("reason", row.Text("reason")),
                ("at", row.Timestamp("removedAt")), ("by", row.Id<StaffId>("removedBy").Value));
        }

        await InsertInsuranceAsync(reader, insurance, cancellationToken);
        await InsertBackgroundAsync(background, cancellationToken);
    }

    private static DateTimeOffset At(DateTime utc) => new(utc, TimeSpan.Zero);

    private static PatientId RequirePatient<T>(PortableRow row, string field, Dictionary<PatientId, T> patients)
    {
        var id = row.Id<PatientId>(field);
        return patients.ContainsKey(id) ? id : throw row.Violation(field, "reference.missing");
    }

    private Task Write(IPortableWriter writer, PortableItemType itemType, string sql, CancellationToken cancellationToken) =>
        PortableSql.WriteAsync(unitOfWork, tenantContext, writer, itemType, sql, cancellationToken);

    private Task Exec(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters) =>
        PortableSql.ExecuteAsync(unitOfWork, tenantContext, sql, cancellationToken, parameters);
}
