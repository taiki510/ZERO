using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>書き出しから入れた栄養指導の記録のうち、依頼に結び付いたもの（依頼の側の取り込みが照らす。nutrition-records.md 10節の (A)）。</summary>
/// <param name="Live">生きているか（取消しておらず、確定した版があるか、確定も破棄もしていない下書きがある）。</param>
public sealed record PortableNutritionRecordLink(
    RecordId RecordId, PatientId Patient, EncounterId Encounter, NutritionRequestRef Request, StaffId RequestedBy, DateTimeOffset CreatedAt, bool Live);

/// <summary>
/// 取り込みの中で、依頼の側（Orders）が栄養指導の記録の結び付きを確かめる公開の口（nutrition-records.md 10節の (A)、ADR-0016）。Records の取り込みの後に呼ぶ。
/// </summary>
public interface IPortableNutritionRecordLinks
{
    /// <summary>いまの医療機関の、依頼に結び付いた栄養指導の記録のすべて（記録の ID の順）。</summary>
    Task<IReadOnlyList<PortableNutritionRecordLink>> ListAsync(CancellationToken cancellationToken);
}

internal sealed class PortableNutritionRecordLinks(IUnitOfWork unitOfWork, ITenantContext tenantContext) : IPortableNutritionRecordLinks
{
    public async Task<IReadOnlyList<PortableNutritionRecordLink>> ListAsync(CancellationToken cancellationToken)
    {
        var result = new List<PortableNutritionRecordLink>();
        await using var command = PortableSql.Command(unitOfWork, tenantContext, """
            SELECT r.id, r.patient_id, r.encounter_id, r.nutrition_request_id, r.nutrition_requested_by, r.created_at,
                   NOT EXISTS (SELECT 1 FROM records.record_voiding x WHERE x.tenant_id = r.tenant_id AND x.record_id = r.id)
                   AND (EXISTS (SELECT 1 FROM records.record_version v WHERE v.tenant_id = r.tenant_id AND v.record_id = r.id)
                        OR EXISTS (SELECT 1 FROM records.record_draft d
                                   WHERE d.tenant_id = r.tenant_id AND d.record_id = r.id AND d.finalized_version_id IS NULL
                                     AND NOT EXISTS (SELECT 1 FROM records.record_draft_discard k
                                                     WHERE k.tenant_id = d.tenant_id AND k.record_id = d.record_id
                                                       AND k.version_number = d.version_number AND k.attempt_number = d.attempt_number)))
            FROM records.clinical_record r
            WHERE r.tenant_id = @tenant AND r.nutrition_request_id IS NOT NULL AND r.encounter_id IS NOT NULL
            ORDER BY r.id
            """);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new PortableNutritionRecordLink(
                new RecordId(reader.GetGuid(0)), new PatientId(reader.GetGuid(1)), new EncounterId(reader.GetGuid(2)), new NutritionRequestRef(reader.GetGuid(3)),
                new StaffId(reader.GetGuid(4)), reader.GetFieldValue<DateTimeOffset>(5), reader.GetBoolean(6)));
        }

        return result;
    }
}

/// <summary>
/// 記録の版の事実（会計連携の栄養指導の明細の取り込みの確かめ。billing-medical-data.md 12.10）。中身（4欄）は持たない。
/// <see cref="ToString"/> は版の ID だけを出す。
/// </summary>
/// <param name="RecordType">記録の種類（栄養指導は nutrition_guidance。種類で分けて照らす。HZ-519）。</param>
public sealed record PortableRecordVersionFacts(
    RecordVersionId Version, RecordId Record, string RecordType, PatientId Patient, EncounterId? Encounter, int VersionNumber, DateTimeOffset ClinicalAt,
    int? GuidanceMinutes, string? GuidanceForm, NutritionRequestRef? Request, StaffId Author)
{
    public override string ToString() => Version.ToString();
}

/// <summary>
/// 取り込みの中で、会計連携の行（送った栄養指導の明細・「直した」の写し）が指す記録の版を確かめる公開の口（billing-medical-data.md 12.10）。Records の取り込みの後に呼ぶ。
/// 作業の単位のトランザクションの中で、アプリの接続（行単位のセキュリティの内側）で、いまの医療機関の中だけを引く。
/// </summary>
public interface IPortableRecordVersionCheck
{
    /// <summary>いまの医療機関の記録の版の事実。見えない版（存在しない・別の医療機関の版）は結果に含めない。</summary>
    Task<IReadOnlyDictionary<RecordVersionId, PortableRecordVersionFacts>> GetVersionsAsync(IReadOnlyCollection<RecordVersionId> versions, CancellationToken cancellationToken);
}

internal sealed class PortableRecordVersionCheck(IUnitOfWork unitOfWork, ITenantContext tenantContext) : IPortableRecordVersionCheck
{
    public async Task<IReadOnlyDictionary<RecordVersionId, PortableRecordVersionFacts>> GetVersionsAsync(
        IReadOnlyCollection<RecordVersionId> versions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(versions);
        var ids = versions.Select(v => v.Value).Distinct().ToArray();
        var result = new Dictionary<RecordVersionId, PortableRecordVersionFacts>();
        if (ids.Length == 0)
        {
            return result;
        }

        await using var command = PortableSql.Command(unitOfWork, tenantContext, """
            SELECT v.id, r.id, r.record_type, r.patient_id, r.encounter_id, v.version_number, v.clinical_at, v.guidance_minutes, v.guidance_form,
                   r.nutrition_request_id, v.author
            FROM records.record_version v
            JOIN records.clinical_record r ON r.tenant_id = v.tenant_id AND r.id = v.record_id
            WHERE v.tenant_id = @tenant AND r.tenant_id = @tenant AND v.id = ANY (@ids)
            """);
        command.Parameters.AddWithValue("ids", ids);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var version = new RecordVersionId(reader.GetGuid(0));
            result[version] = new PortableRecordVersionFacts(version, new RecordId(reader.GetGuid(1)), reader.GetString(2), new PatientId(reader.GetGuid(3)),
                reader.IsDBNull(4) ? null : new EncounterId(reader.GetGuid(4)), reader.GetInt32(5), reader.GetFieldValue<DateTimeOffset>(6),
                reader.IsDBNull(7) ? null : reader.GetInt16(7), reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : new NutritionRequestRef(reader.GetGuid(9)), new StaffId(reader.GetGuid(10)));
        }

        return result;
    }
}

/// <summary>
/// 栄養指導の記録の書き出し・取り込み（#538、nutrition-records.md 10節）。既読と取消の確かめの2表と、記録・下書き・版の新しい列。
/// 取り込みでは、時間・形・依頼の列の値（V）と、既読・取消の確かめの決まり（O）を確かめる。依頼の患者との照合（A）は依頼の側（Orders）が行う。
/// </summary>
internal sealed partial class RecordsPortableSection
{
    internal static readonly PortableItemType NutritionRead = new("records.nutrition_record_read", "records/nutrition_record_read.ndjson",
        ["recordId", "versionId", "versionNumber", "patientId", "readBy", "readAt", "readRequestId"], RecordsPortability.NutritionSinceFormatVersion);

    internal static readonly PortableItemType NutritionVoidAck = new("records.nutrition_record_void_ack", "records/nutrition_record_void_ack.ndjson",
        ["recordId", "patientId", "ackedBy", "ackedAt", "ackRequestId"], RecordsPortability.NutritionSinceFormatVersion);

    /// <summary>取り込む既読・取消の確かめ（記録ごと）。</summary>
    private sealed record NutritionImport(IReadOnlyDictionary<RecordId, List<PortableRow>> Reads, IReadOnlyDictionary<RecordId, PortableRow> VoidAcks);

    private async Task ExportNutritionAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, NutritionRead, """
            SELECT record_id, version_id, version_number, patient_id, read_by, read_at, read_request_id
            FROM records.nutrition_record_read WHERE tenant_id = @tenant ORDER BY record_id, version_number, read_by
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, NutritionVoidAck, """
            SELECT record_id, patient_id, acked_by, acked_at, ack_request_id
            FROM records.nutrition_record_void_ack WHERE tenant_id = @tenant ORDER BY record_id, acked_by
            """, cancellationToken);
    }

    /// <summary>作成・保存・確定・訂正・取消・破棄の時点の職種（3.3 の (B)）：栄養指導の記録は record.nutrition.write、医師の記録は今のまま。</summary>
    private static Operation WriteOperationOf(PortableRow recordRow) =>
        recordRow.Text("recordType") == RecordCodes.NutritionGuidance ? Operation.NutritionRecordWrite : Operation.PhysicianRecordWrite;

    private static int? GuidanceMinutesOf(PortableRow row) => row.IsNull("guidanceMinutes") ? null : row.Number32("guidanceMinutes");

    private static string? GuidanceFormOf(PortableRow row) => row.NullableText("guidanceForm");

    private static Guid? NullableUuidOf(PortableRow row, string field) => row.NullableUuid(field);

    /// <summary>
    /// 時間・形・依頼の列（10節の (V)。DB の CHECK・トリガーと同じ決まりを、何も入れる前に行と項目を名指して止める）：依頼の2列は栄養指導の記録だけで、
    /// そろって有るか無いか。時間は1〜600、形は決まった値。栄養指導でない下書き・版には時間・形がなく、栄養指導の版にはある。
    /// </summary>
    private static void CheckNutritionColumns(
        IReadOnlyDictionary<RecordId, PortableRow> records, IEnumerable<(PortableRow Row, RecordId Record)> versions, IEnumerable<(PortableRow Row, RecordId Record)> drafts)
    {
        foreach (var row in records.Values)
        {
            var nutrition = row.Text("recordType") == RecordCodes.NutritionGuidance;
            var request = row.NullableUuid("nutritionRequestId");
            var requestedBy = row.NullableUuid("nutritionRequestedBy");
            if ((request is null) != (requestedBy is null))
            {
                throw row.Violation(request is null ? "nutritionRequestId" : "nutritionRequestedBy", "value.invalid");
            }

            if (!nutrition && request is not null)
            {
                throw row.Violation("nutritionRequestId", "value.invalid");
            }
        }

        foreach (var (row, record, isVersion) in versions.Select(v => (v.Row, v.Record, true)).Concat(drafts.Select(d => (d.Row, d.Record, false))))
        {
            var nutrition = records[record].Text("recordType") == RecordCodes.NutritionGuidance;
            var minutes = row.IsNull("guidanceMinutes") ? (long?)null : row.Number("guidanceMinutes");
            var form = GuidanceFormOf(row);
            if (minutes is { } m && m is < 1 or > 600)
            {
                throw row.Violation("guidanceMinutes", "value.out_of_range");
            }

            if (form is not null && !RecordCodes.GuidanceForms.Contains(form))
            {
                throw row.Violation("guidanceForm", "value.invalid");
            }

            if (!nutrition && (minutes is not null || form is not null))
            {
                throw row.Violation(minutes is not null ? "guidanceMinutes" : "guidanceForm", "value.invalid");
            }

            if (nutrition && isVersion && (minutes is null || form is null))
            {
                throw row.Violation(minutes is null ? "guidanceMinutes" : "guidanceForm", "value.required");
            }
        }
    }

    /// <summary>
    /// 既読と取消の確かめを読んで照らす（10節の (O)）：既読・確かめの職員は記録の依頼した医師、既読は同じ記録・同じ患者の確定した版を指し、確定の後。
    /// 取消の確かめは取消した記録で、その医師の既読がどれかの版にあり、取消の後。
    /// </summary>
    private static NutritionImport ReadNutritionRows(
        IPortableReader reader, Dictionary<RecordId, PortableRow> records,
        Dictionary<RecordVersionId, (PortableRow Row, RecordId Record, int Number, DateTime FinalizedAt)> versions, Dictionary<RecordId, PortableRow> voidings)
    {
        var reads = new Dictionary<RecordId, List<PortableRow>>();
        var readKeys = new HashSet<(RecordVersionId, StaffId)>();
        foreach (var row in reader.Rows(NutritionRead))
        {
            var record = row.Id<RecordId>("recordId");
            if (!records.TryGetValue(record, out var recordRow))
            {
                throw row.Violation("recordId", "reference.missing");
            }

            if (row.Id<PatientId>("patientId") != recordRow.Id<PatientId>("patientId"))
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }

            var readBy = row.Id<StaffId>("readBy");
            if (recordRow.NullableId<StaffId>("nutritionRequestedBy") != readBy)
            {
                throw row.Violation("readBy", "records.nutrition_read_not_requester");
            }

            var versionId = row.Id<RecordVersionId>("versionId");
            if (!versions.TryGetValue(versionId, out var version) || version.Record != record || version.Number != row.Number32("versionNumber"))
            {
                throw row.Violation("versionId", "reference.missing");
            }

            if (row.Timestamp("readAt") < version.FinalizedAt)
            {
                throw row.Violation("readAt", "records.time_out_of_order");
            }

            if (!readKeys.Add((versionId, readBy)))
            {
                throw row.Violation("versionId", "value.duplicate");
            }

            (reads.TryGetValue(record, out var list) ? list : reads[record] = []).Add(row);
        }

        var acks = new Dictionary<RecordId, PortableRow>();
        foreach (var row in reader.Rows(NutritionVoidAck))
        {
            var record = row.Id<RecordId>("recordId");
            if (!records.TryGetValue(record, out var recordRow))
            {
                throw row.Violation("recordId", "reference.missing");
            }

            if (row.Id<PatientId>("patientId") != recordRow.Id<PatientId>("patientId"))
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }

            var ackedBy = row.Id<StaffId>("ackedBy");
            if (recordRow.NullableId<StaffId>("nutritionRequestedBy") != ackedBy)
            {
                throw row.Violation("ackedBy", "records.nutrition_read_not_requester");
            }

            if (!voidings.TryGetValue(record, out var voiding))
            {
                throw row.Violation("recordId", "reference.missing");
            }

            if (!reads.TryGetValue(record, out var readRows) || !readRows.Any(r => r.Id<StaffId>("readBy") == ackedBy))
            {
                throw row.Violation("recordId", "records.nutrition_void_ack_without_read");
            }

            if (row.Timestamp("ackedAt") < voiding.Timestamp("voidedAt"))
            {
                throw row.Violation("ackedAt", "records.time_out_of_order");
            }

            if (!acks.TryAdd(record, row))
            {
                throw row.Violation("recordId", "value.duplicate");
            }
        }

        return new NutritionImport(reads, acks);
    }

    private async Task InsertNutritionReadsAsync(NutritionImport nutrition, RecordId record, CancellationToken cancellationToken)
    {
        foreach (var row in nutrition.Reads.GetValueOrDefault(record) ?? [])
        {
            await Exec("""
                INSERT INTO records.nutrition_record_read (tenant_id, version_id, read_by, record_id, version_number, patient_id, read_at, read_request_id)
                VALUES (@tenant, @version, @by, @record, @number, @patient, @at, @request)
                """, cancellationToken, ("version", row.Uuid("versionId")), ("by", row.Uuid("readBy")), ("record", record.Value),
                ("number", row.Number32("versionNumber")), ("patient", row.Uuid("patientId")), ("at", row.Timestamp("readAt")), ("request", row.Uuid("readRequestId")));
        }
    }

    private async Task InsertNutritionVoidAckAsync(NutritionImport nutrition, RecordId record, CancellationToken cancellationToken)
    {
        if (nutrition.VoidAcks.GetValueOrDefault(record) is { } row)
        {
            await Exec("""
                INSERT INTO records.nutrition_record_void_ack (tenant_id, record_id, acked_by, patient_id, acked_at, ack_request_id)
                VALUES (@tenant, @record, @by, @patient, @at, @request)
                """, cancellationToken, ("record", record.Value), ("by", row.Uuid("ackedBy")), ("patient", row.Uuid("patientId")), ("at", row.Timestamp("ackedAt")),
                ("request", row.Uuid("ackRequestId")));
        }
    }
}
