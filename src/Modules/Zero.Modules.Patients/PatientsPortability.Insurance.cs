using System.Text.Json.Nodes;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Patients.Insurance;

namespace Zero.Modules.Patients;

/// <summary>取り込んだ保険の版の事実（他のモジュールの取り込みが、保険の版を指す行を確かめるため。tenant-export.md 19.3）。番号などの中身は持たない。</summary>
public sealed record PortableInsuranceVersionFacts(InsuranceVersionId VersionId, InsuranceId InsuranceId, PatientId PatientId, InsuranceKind Kind, DateTimeOffset RecordedAt);

/// <summary>
/// 取り込みの中で、他のモジュールの行が指す保険の版を確かめる公開の口（tenant-export.md 19.3 の (A)、ADR-0016）。Patients の取り込みの後に呼ぶ。
/// 医療機関は作業の単位の医療機関だけ（行単位のセキュリティにより、別の医療機関の版は「ない」）。
/// </summary>
public interface IPortableInsuranceCheck
{
    /// <summary>いまの医療機関にある版の事実。ない版は結果に含めない。</summary>
    Task<IReadOnlyDictionary<InsuranceVersionId, PortableInsuranceVersionFacts>> GetVersionsAsync(IReadOnlyCollection<InsuranceVersionId> versions, CancellationToken cancellationToken);

    /// <summary>いまの医療機関にある件の事実（患者・種類）。ない件は結果に含めない（受付の資格確認の取り込み。reception-insurance.md 8節の (A)。#530）。</summary>
    Task<IReadOnlyDictionary<InsuranceId, PortableInsuranceFacts>> GetInsurancesAsync(IReadOnlyCollection<InsuranceId> insurances, CancellationToken cancellationToken);

    /// <summary>いまの医療機関にある確かめの記録の事実（患者・件・方法・記録した職員）。ない行は結果に含めない（#530）。</summary>
    Task<IReadOnlyDictionary<Guid, PortableInsuranceVerificationFacts>> GetVerificationsAsync(IReadOnlyCollection<Guid> verifications, CancellationToken cancellationToken);
}

/// <summary>取り込んだ保険の件の事実（番号などの中身は持たない。#530）。</summary>
public sealed record PortableInsuranceFacts(InsuranceId InsuranceId, PatientId PatientId, InsuranceKind Kind);

/// <summary>取り込んだ確かめの記録の事実（確かめた日は持たない：受付の側では比べない。reception-insurance.md 8節の (A)。#530）。</summary>
public sealed record PortableInsuranceVerificationFacts(Guid VerificationId, PatientId PatientId, InsuranceId InsuranceId, InsuranceVerificationMethod Method, StaffId RecordedBy);

internal sealed class PortableInsuranceCheck(IUnitOfWork unitOfWork, ITenantContext tenantContext) : IPortableInsuranceCheck
{
    public async Task<IReadOnlyDictionary<InsuranceVersionId, PortableInsuranceVersionFacts>> GetVersionsAsync(
        IReadOnlyCollection<InsuranceVersionId> versions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(versions);
        var result = new Dictionary<InsuranceVersionId, PortableInsuranceVersionFacts>();
        if (versions.Count == 0)
        {
            return result;
        }

        await using var command = PortableSql.Command(unitOfWork, tenantContext,
            "SELECT id, insurance_id, patient_id, kind, recorded_at FROM patients.insurance_version WHERE tenant_id = @tenant AND id = ANY (@ids)");
        command.Parameters.AddWithValue("ids", versions.Select(v => v.Value).Distinct().ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = InsuranceVersionId.From(reader.GetGuid(0));
            result[id] = new PortableInsuranceVersionFacts(id, InsuranceId.From(reader.GetGuid(1)), PatientId.From(reader.GetGuid(2)),
                InsuranceCodes.Kind(reader.GetString(3)), new DateTimeOffset(reader.GetFieldValue<DateTime>(4), TimeSpan.Zero));
        }

        return result;
    }

    public async Task<IReadOnlyDictionary<InsuranceId, PortableInsuranceFacts>> GetInsurancesAsync(IReadOnlyCollection<InsuranceId> insurances, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(insurances);
        var result = new Dictionary<InsuranceId, PortableInsuranceFacts>();
        if (insurances.Count == 0)
        {
            return result;
        }

        await using var command = PortableSql.Command(unitOfWork, tenantContext,
            "SELECT id, patient_id, kind FROM patients.insurance WHERE tenant_id = @tenant AND id = ANY (@ids)");
        command.Parameters.AddWithValue("ids", insurances.Select(i => i.Value).Distinct().ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = InsuranceId.From(reader.GetGuid(0));
            result[id] = new PortableInsuranceFacts(id, PatientId.From(reader.GetGuid(1)), InsuranceCodes.Kind(reader.GetString(2)));
        }

        return result;
    }

    public async Task<IReadOnlyDictionary<Guid, PortableInsuranceVerificationFacts>> GetVerificationsAsync(IReadOnlyCollection<Guid> verifications, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(verifications);
        var result = new Dictionary<Guid, PortableInsuranceVerificationFacts>();
        if (verifications.Count == 0)
        {
            return result;
        }

        await using var command = PortableSql.Command(unitOfWork, tenantContext,
            "SELECT id, patient_id, insurance_id, method, recorded_by FROM patients.insurance_verification WHERE tenant_id = @tenant AND id = ANY (@ids)");
        command.Parameters.AddWithValue("ids", verifications.Distinct().ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = reader.GetGuid(0);
            result[id] = new PortableInsuranceVerificationFacts(id, PatientId.From(reader.GetGuid(1)), InsuranceId.From(reader.GetGuid(2)),
                InsuranceCodes.Method(reader.GetString(3)), StaffId.From(reader.GetGuid(4)));
        }

        return result;
    }
}

/// <summary>
/// 保険の4表（docs/specs/insurance.md 8節、tenant-export.md 19節、#612）。4表とも全列を書き出し、今の版は作り直さない（版の表だけが正本で、今の版は照会で決まる）。
/// 取り込みでは、DB の制約が確かめない判断（版の連なり、件・版・確かめ・確かめ終わりの患者の組、時点の職種、確かめた日、値の形、版のない件）を確かめる（19.3）。値は出さない。
/// </summary>
internal sealed partial class PatientsPortableSection
{
    /// <summary>保険の4表を足した形の版（tenant-export.md 5.4・19.4）。</summary>
    internal const int InsuranceSinceVersion = 13;

    /// <summary>形の版12以下の書き出し（保険がない）。取り込みは保険0件で入れ、知らせる（19.4）。</summary>
    internal const string InsuranceNotInExportRule = "patients.insurance_not_in_export";

    /// <summary>件ごとの版が1から欠けずに続かない・前の版の番号と状態が前の行と合わない（insurance.md 8.2）。</summary>
    internal const string InsuranceVersionSequenceRule = "patients.insurance_version_sequence_broken";

    /// <summary>確かめた日が、記録した日（Asia/Tokyo）より後（insurance.md 8.2）。</summary>
    internal const string VerifiedOnAfterRecordedRule = "patients.insurance_verified_on_after_recorded";

    /// <summary>版のない件（#612 の受入条件。通常の記録は件と版1を同時に作る）。</summary>
    internal const string InsuranceWithoutVersionsRule = "patients.insurance_without_versions";

    /// <summary>版の種類が件の種類と違う（DB の複合の外部キーでも止まる。先に規則の符号で拒む）。</summary>
    internal const string InsuranceKindMismatchRule = "patients.insurance_kind_mismatch";

    /// <summary>許されない移り方（作る→直す→取り消す。取り消した件の後に版はない。DB の CHECK でも止まる）。</summary>
    internal const string InsuranceTransitionRule = "patients.insurance_version_transition_invalid";

    /// <summary>確かめ終わりが、直した・取り消した版でない版を指す、または版の変更の種類と合わない。</summary>
    internal const string InsuranceAcknowledgementKindRule = "patients.insurance_acknowledgement_kind_mismatch";

    private const string ValueInvalid = "value.invalid";

    private static readonly TimeZoneInfo ClinicTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    /// <summary>許す移り方（変更の種類、状態、前の状態。前の状態のない版1は "none"）。DB の ck_insurance_version_transition と同じ。</summary>
    private static readonly HashSet<(string ChangeKind, string Status, string PrevStatus)> AllowedTransitions =
    [
        (InsuranceCodes.Created, InsuranceCodes.Active, "none"),
        (InsuranceCodes.Updated, InsuranceCodes.Active, InsuranceCodes.Active),
        (InsuranceCodes.Retracted, InsuranceCodes.Retracted, InsuranceCodes.Active),
    ];

    internal static readonly PortableItemType Insurance = new("patients.insurance", "patients/insurance.ndjson",
        ["id", "patientId", "kind", "requestId", "createdAt", "createdBy"], SinceFormatVersion: InsuranceSinceVersion);

    internal static readonly PortableItemType InsuranceVersion = new("patients.insurance_version", "patients/insurance_version.ndjson",
    [
        "id", "patientId", "insuranceId", "kind", "version", "changeKind", "status", "prevVersion", "prevStatus", "insurerNumber", "insuredSymbol", "insuredNumber",
        "insuredBranch", "insuredRelationship", "payerNumber", "recipientNumber", "validFrom", "validTo", "reason", "recordedAt", "recordedBy",
    ], SinceFormatVersion: InsuranceSinceVersion);

    internal static readonly PortableItemType InsuranceVerification = new("patients.insurance_verification", "patients/insurance_verification.ndjson",
        ["id", "patientId", "insuranceId", "verifiedOn", "method", "requestId", "recordedAt", "recordedBy"], SinceFormatVersion: InsuranceSinceVersion);

    internal static readonly PortableItemType InsuranceAcknowledgement = new("patients.insurance_review_acknowledgement", "patients/insurance_review_acknowledgement.ndjson",
        ["id", "patientId", "insuranceVersionId", "changeKind", "acknowledgedAt", "acknowledgedBy"], SinceFormatVersion: InsuranceSinceVersion);

    private readonly List<PortableNotice> _notices = [];

    private async Task ExportInsuranceAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        await Write(writer, Insurance, "SELECT id, patient_id, kind, request_id, created_at, created_by FROM patients.insurance WHERE tenant_id = @tenant ORDER BY id", cancellationToken);
        await Write(writer, InsuranceVersion, """
            SELECT id, patient_id, insurance_id, kind, version, change_kind, status, prev_version, prev_status, insurer_number, insured_symbol, insured_number,
                   insured_branch, insured_relationship, payer_number, recipient_number, valid_from, valid_to, reason, recorded_at, recorded_by
            FROM patients.insurance_version WHERE tenant_id = @tenant ORDER BY insurance_id, version
            """, cancellationToken);
        await Write(writer, InsuranceVerification, """
            SELECT id, patient_id, insurance_id, verified_on, method, request_id, recorded_at, recorded_by
            FROM patients.insurance_verification WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, InsuranceAcknowledgement, """
            SELECT id, patient_id, insurance_version_id, change_kind, acknowledged_at, acknowledged_by
            FROM patients.insurance_review_acknowledgement WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
    }

    /// <summary>
    /// 保険の4表の確かめ（19.3）。DB に触れない。職員の確かめは <paramref name="staffUses"/> に足す（呼ぶ側がまとめて確かめる）。
    /// 返すのは、入れる順（件ごとに版の番号の順）に並べた版の行。
    /// </summary>
    private List<PortableRow> ValidateInsurance(IPortableReader reader, HashSet<PatientId> patients, List<(PortableRow Row, string Field, PortableStaffUse Use)> staffUses)
    {
        if (FormatVersionOf(reader) < InsuranceSinceVersion)
        {
            // 古い目録からは、元に保険の記録があったかは分からないので、いつも知らせる（care.not_in_export と同じ考え方）。
            _notices.Add(new PortableNotice(Insurance.Name, null, InsuranceNotInExportRule));
            return [];
        }

        // 1. 件。患者は書き出しの中の患者（reference.missing）。
        var insurances = new Dictionary<Guid, (PortableRow Row, PatientId Patient, string Kind)>();
        foreach (var row in reader.Rows(Insurance))
        {
            var patient = row.Id<PatientId>("patientId");
            if (!patients.Contains(patient))
            {
                throw row.Violation("patientId", "reference.missing");
            }

            var kind = row.Text("kind");
            if (kind is not (InsuranceCodes.Medical or InsuranceCodes.PublicExpense))
            {
                throw row.Violation("kind", ValueInvalid);
            }

            _ = row.Uuid("requestId");
            if (!insurances.TryAdd(row.Id<InsuranceId>("id").Value, (row, patient, kind)))
            {
                throw row.Violation("id", "value.duplicate");
            }

            staffUses.Add((row, "createdBy", new PortableStaffUse(row.Id<StaffId>("createdBy"), At(row.Timestamp("createdAt")), Operation.InsuranceRecord)));
        }

        // 2. 版。件は書き出しの中の件で、患者・種類は件と同じ（HZ-301。患者の組は DB の複合の外部キーでも止まるが、先に規則の符号で拒む）。値の形は 4.2節の値の決まり。
        var versions = new Dictionary<Guid, (PortableRow Row, Guid Insurance, PatientId Patient, string ChangeKind)>();
        foreach (var row in reader.Rows(InsuranceVersion))
        {
            var insuranceId = row.Id<InsuranceId>("insuranceId").Value;
            if (!insurances.TryGetValue(insuranceId, out var insurance))
            {
                throw row.Violation("insuranceId", "reference.missing");
            }

            var patient = row.Id<PatientId>("patientId");
            if (patient != insurance.Patient)
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }

            if (row.Text("kind") != insurance.Kind)
            {
                throw row.Violation("kind", InsuranceKindMismatchRule);
            }

            ValidateContent(row, insurance.Kind);
            var changeKind = row.Text("changeKind");
            _ = row.Number32("version");
            if (!versions.TryAdd(row.Id<InsuranceVersionId>("id").Value, (row, insuranceId, patient, changeKind)))
            {
                throw row.Violation("id", "value.duplicate");
            }

            staffUses.Add((row, "recordedBy", new PortableStaffUse(row.Id<StaffId>("recordedBy"), At(row.Timestamp("recordedAt")), Operation.InsuranceRecord)));
        }

        // 3. 件ごとの版の連なり：版のない件はない（記録は件と版1を同時に作る）。版は1から欠けずに続き、前の版の番号・状態は1つ前の行と同じで、移り方は決まったものだけ。
        var byInsurance = versions.Values.GroupBy(v => v.Insurance).ToDictionary(g => g.Key, g => g.Select(v => v.Row).OrderBy(r => r.Number32("version")).ToList());
        var ordered = new List<PortableRow>();
        foreach (var (id, insurance) in insurances)
        {
            if (!byInsurance.TryGetValue(id, out var chain))
            {
                throw insurance.Row.Violation("id", InsuranceWithoutVersionsRule);
            }

            string? previousStatus = null;
            for (var i = 0; i < chain.Count; i++)
            {
                var row = chain[i];
                if (row.Number32("version") != i + 1)
                {
                    throw row.Violation("version", InsuranceVersionSequenceRule);
                }

                var prevVersion = row.NullableNumber("prevVersion");
                var prevStatus = row.NullableText("prevStatus");
                if (i == 0 ? prevVersion is not null || prevStatus is not null : prevVersion != i || prevStatus != previousStatus)
                {
                    throw row.Violation("prevVersion", InsuranceVersionSequenceRule);
                }

                var status = row.Text("status");
                if (!AllowedTransitions.Contains((row.Text("changeKind"), status, prevStatus ?? "none")))
                {
                    throw row.Violation("changeKind", InsuranceTransitionRule);
                }

                // 理由：作るときはなく、取り消すときは要る（DB の CHECK と同じ）。
                var changeKind = row.Text("changeKind");
                if ((changeKind == InsuranceCodes.Created && !row.IsNull("reason")) || (changeKind == InsuranceCodes.Retracted && row.IsNull("reason")))
                {
                    throw row.Violation("reason", ValueInvalid);
                }

                previousStatus = status;
                ordered.Add(row);
            }
        }

        // 4. 確かめ。件は書き出しの中の件で、患者は件と同じ。確かめた日は記録した日（Asia/Tokyo）以前。
        var verificationIds = new HashSet<Guid>();
        foreach (var row in reader.Rows(InsuranceVerification))
        {
            if (!insurances.TryGetValue(row.Id<InsuranceId>("insuranceId").Value, out var insurance))
            {
                throw row.Violation("insuranceId", "reference.missing");
            }

            if (row.Id<PatientId>("patientId") != insurance.Patient)
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }

            if (!InsuranceCodes.Methods.Contains(row.Text("method"), StringComparer.Ordinal))
            {
                throw row.Violation("method", ValueInvalid);
            }

            _ = row.Uuid("requestId");
            var recordedAt = row.Timestamp("recordedAt");
            if (row.Date("verifiedOn") > DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(recordedAt, ClinicTimeZone)))
            {
                throw row.Violation("verifiedOn", VerifiedOnAfterRecordedRule);
            }

            if (!verificationIds.Add(row.Uuid("id")))
            {
                throw row.Violation("id", "value.duplicate");
            }

            staffUses.Add((row, "recordedBy", new PortableStaffUse(row.Id<StaffId>("recordedBy"), At(recordedAt), Operation.InsuranceRecord)));
        }

        // 5. 確かめ終わり。版は書き出しの中の、直した・取り消した版で、患者・変更の種類は版と同じ。1つの版に1つ。
        var acknowledged = new HashSet<Guid>();
        foreach (var row in reader.Rows(InsuranceAcknowledgement))
        {
            var versionId = row.Id<InsuranceVersionId>("insuranceVersionId").Value;
            if (!versions.TryGetValue(versionId, out var version))
            {
                throw row.Violation("insuranceVersionId", "reference.missing");
            }

            if (row.Id<PatientId>("patientId") != version.Patient)
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }

            var changeKind = row.Text("changeKind");
            if (changeKind != version.ChangeKind || changeKind is not (InsuranceCodes.Updated or InsuranceCodes.Retracted))
            {
                throw row.Violation("changeKind", InsuranceAcknowledgementKindRule);
            }

            _ = row.Uuid("id");
            if (!acknowledged.Add(versionId))
            {
                throw row.Violation("insuranceVersionId", "value.duplicate");
            }

            staffUses.Add((row, "acknowledgedBy", new PortableStaffUse(row.Id<StaffId>("acknowledgedBy"), At(row.Timestamp("acknowledgedAt")), Operation.InsuranceRecord)));
        }

        return ordered;
    }

    /// <summary>版の中身の値の形（insurance.md 4.2節の値の決まり。保存の形で書かれていること）。反していれば value.invalid。</summary>
    private static void ValidateContent(PortableRow row, string kind)
    {
        string[] medicalFields = ["insurerNumber", "insuredSymbol", "insuredNumber", "insuredBranch", "insuredRelationship"];
        string[] publicFields = ["payerNumber", "recipientNumber"];
        foreach (var field in kind == InsuranceCodes.Medical ? publicFields : medicalFields)
        {
            if (!row.IsNull(field))
            {
                throw row.Violation(field, ValueInvalid);
            }
        }

        if (kind == InsuranceCodes.Medical)
        {
            Require(row, "insurerNumber", InsuranceDigits.IsDigits(row.NullableText("insurerNumber"), 6, 8));
            Require(row, "insuredSymbol", row.IsNull("insuredSymbol") || IsStoredText(row.NullableText("insuredSymbol")!, 40));
            Require(row, "insuredNumber", row.NullableText("insuredNumber") is { } number && IsStoredText(number, 40));
            Require(row, "insuredBranch", row.IsNull("insuredBranch") || InsuranceDigits.IsDigits(row.NullableText("insuredBranch"), 2));
            Require(row, "insuredRelationship", row.NullableText("insuredRelationship") is "insured" or "dependent");
        }
        else
        {
            Require(row, "payerNumber", InsuranceDigits.IsDigits(row.NullableText("payerNumber"), 8));
            Require(row, "recipientNumber", row.IsNull("recipientNumber") || InsuranceDigits.IsDigits(row.NullableText("recipientNumber"), 7));
        }

        var from = row.IsNull("validFrom") ? (DateOnly?)null : row.Date("validFrom");
        var to = row.IsNull("validTo") ? (DateOnly?)null : row.Date("validTo");
        Require(row, "validFrom", from is null || to is null || from <= to);

        if (row.NullableText("reason") is { } reason)
        {
            Require(row, "reason", !DemographicsInput.HasForbiddenCharacters(reason, allowNewline: true)
                && reason.Trim(' ', '　', '\n', '\r') == reason && reason.Length > 0 && reason.EnumerateRunes().Count() <= 500);
        }

        static void Require(PortableRow row, string field, bool ok)
        {
            if (!ok)
            {
                throw row.Violation(field, ValueInvalid);
            }
        }
    }

    /// <summary>記号・番号の保存の形：前後の空白を除いた1文字以上で、共通の拒否（制御文字など）に当たらない。</summary>
    private static bool IsStoredText(string text, int max) =>
        text.Length > 0 && text.Trim(' ', '　') == text && !DemographicsInput.HasForbiddenCharacters(text) && text.EnumerateRunes().Count() <= max;

    /// <summary>件 → 版（件ごとに番号の順。前の版の外部キーのため）→ 確かめ → 確かめ終わりの順に入れる。</summary>
    private async Task InsertInsuranceAsync(IPortableReader reader, List<PortableRow> versions, CancellationToken cancellationToken)
    {
        foreach (var row in reader.Rows(Insurance))
        {
            await Exec("""
                INSERT INTO patients.insurance (id, tenant_id, patient_id, kind, request_id, created_at, created_by)
                VALUES (@id, @tenant, @patient, @kind, @request, @at, @by)
                """, cancellationToken, ("id", row.Id<InsuranceId>("id").Value), ("patient", row.Id<PatientId>("patientId").Value), ("kind", row.Text("kind")),
                ("request", row.Uuid("requestId")), ("at", row.Timestamp("createdAt")), ("by", row.Id<StaffId>("createdBy").Value));
        }

        foreach (var row in versions)
        {
            await Exec("""
                INSERT INTO patients.insurance_version
                  (id, tenant_id, patient_id, insurance_id, kind, version, change_kind, status, prev_version, prev_status, insurer_number, insured_symbol,
                   insured_number, insured_branch, insured_relationship, payer_number, recipient_number, valid_from, valid_to, reason, recorded_at, recorded_by)
                VALUES (@id, @tenant, @patient, @insurance, @kind, @version, @change, @status, @prevVersion, @prevStatus, @insurer, @symbol, @number, @branch,
                        @relationship, @payer, @recipient, @from, @to, @reason, @at, @by)
                """, cancellationToken, ("id", row.Id<InsuranceVersionId>("id").Value), ("patient", row.Id<PatientId>("patientId").Value),
                ("insurance", row.Id<InsuranceId>("insuranceId").Value), ("kind", row.Text("kind")), ("version", row.Number32("version")),
                ("change", row.Text("changeKind")), ("status", row.Text("status")), ("prevVersion", row.IsNull("prevVersion") ? null : row.Number32("prevVersion")),
                ("prevStatus", row.NullableText("prevStatus")), ("insurer", row.NullableText("insurerNumber")), ("symbol", row.NullableText("insuredSymbol")),
                ("number", row.NullableText("insuredNumber")), ("branch", row.NullableText("insuredBranch")), ("relationship", row.NullableText("insuredRelationship")),
                ("payer", row.NullableText("payerNumber")), ("recipient", row.NullableText("recipientNumber")),
                ("from", row.IsNull("validFrom") ? null : row.Date("validFrom")), ("to", row.IsNull("validTo") ? null : row.Date("validTo")),
                ("reason", row.NullableText("reason")), ("at", row.Timestamp("recordedAt")), ("by", row.Id<StaffId>("recordedBy").Value));
        }

        foreach (var row in reader.Rows(InsuranceVerification))
        {
            await Exec("""
                INSERT INTO patients.insurance_verification (id, tenant_id, patient_id, insurance_id, verified_on, method, request_id, recorded_at, recorded_by)
                VALUES (@id, @tenant, @patient, @insurance, @on, @method, @request, @at, @by)
                """, cancellationToken, ("id", row.Uuid("id")), ("patient", row.Id<PatientId>("patientId").Value), ("insurance", row.Id<InsuranceId>("insuranceId").Value),
                ("on", row.Date("verifiedOn")), ("method", row.Text("method")), ("request", row.Uuid("requestId")), ("at", row.Timestamp("recordedAt")),
                ("by", row.Id<StaffId>("recordedBy").Value));
        }

        foreach (var row in reader.Rows(InsuranceAcknowledgement))
        {
            await Exec("""
                INSERT INTO patients.insurance_review_acknowledgement (id, tenant_id, patient_id, insurance_version_id, change_kind, acknowledged_at, acknowledged_by)
                VALUES (@id, @tenant, @patient, @version, @change, @at, @by)
                """, cancellationToken, ("id", row.Uuid("id")), ("patient", row.Id<PatientId>("patientId").Value),
                ("version", row.Id<InsuranceVersionId>("insuranceVersionId").Value), ("change", row.Text("changeKind")), ("at", row.Timestamp("acknowledgedAt")),
                ("by", row.Id<StaffId>("acknowledgedBy").Value));
        }
    }

    private static int FormatVersionOf(IPortableReader reader) =>
        reader.ManifestEntry("formatVersion") is JsonValue v && v.TryGetValue<int>(out var version) ? version : PortableFolderReader.CurrentVersion;
}
