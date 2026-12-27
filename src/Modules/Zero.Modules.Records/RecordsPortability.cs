using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>書き出し・取り込みの登録（運用者の手順が組み立てる。docs/specs/tenant-export.md 3節）。</summary>
public static class RecordsPortability
{
    /// <summary>予診と測定の項目の6つの項目の種類を足した形の版（preinterview.md 14節、tenant-export.md 5.4節、#531。版9は #554 が使ったので、その次）。</summary>
    public const int PreinterviewSinceFormatVersion = 10;

    /// <summary>記録の追記の3列（addendumOfRecordId・addendumOfVersionId・addendumOfVersionNumber）を足した形の版（#548、record-addenda.md 10節。版14は #530 が使ったので、その次）。</summary>
    public const int AddendumSinceFormatVersion = 15;

    /// <summary>
    /// 栄養指導の記録（記録の依頼の2列、下書き・版の時間・形の2列、既読・取消の確かめの2表）を足した形の版（#538、nutrition-records.md 10節）。
    /// はじめ main の版20（#910）の次の版21で作ったが、#545（手での戻しと受付の設定）が先に版21を使ったので、その次。
    /// 古い版には栄養指導の記録がない（種類がなかった）ので、知らせは要らない。
    /// </summary>
    public const int NutritionSinceFormatVersion = 22;

    /// <summary>
    /// 記録のひな形の3つの表を足した形の版（#547、record-templates.md 9節、tenant-export.md 28節）。古い版の医療機関にひな形はないので、知らせは出さない。
    /// </summary>
    public const int RecordTemplateSinceFormatVersion = 28;

    /// <summary>
    /// O欄への引用の2表（records/record_draft_quotation.ndjson・records/record_version_quotation.ndjson）を足した形の版（#535、record-quotations.md 9.1。版26は #949、版27は #541、版28は #547）。
    /// 古い版には引用がなかったので、0件として読み、知らせは要らない。
    /// </summary>
    public const int QuotationSinceFormatVersion = 29;

    /// <summary>
    /// 記録の版の印刷の2表（records/record_version_print.ndjson・records/record_version_print_lab_link.ndjson）を足した形の版（#550 の D、documents.md 7.4.4。版36は #84）。
    /// 古い版には記録の印刷がなかったので、0件として読み、知らせは要らない。
    /// </summary>
    public const int PrintSinceFormatVersion = 37;

    /// <summary>診療録の部分を登録する。AddZeroKernel と、Access・Patients・Reception の書き出し・取り込みの登録の後に呼ぶ。</summary>
    public static IServiceCollection AddRecordsPortability(this IServiceCollection services)
    {
        services.AddScoped<ITenantPortableSection, RecordsPortableSection>();
        services.AddScoped<IPortableRecordVersionCheck, PortableRecordVersionCheck>(); // 会計連携の栄養指導の明細の確かめ（billing-medical-data.md 12.10。#543）
        services.AddScoped<IPortableNutritionRecordLinks, PortableNutritionRecordLinks>(); // 依頼の側（Orders）の取り込みが確かめる（nutrition-records.md 10節の (A)）
        services.AddScoped<IPortableRecordQuotationCheck, PortableRecordQuotationCheck>(); // 検査結果の側（Orders）の取り込みが引用の出所と写しを確かめる（record-quotations.md 9.3）
        services.AddScoped<IPortableRecordPrintCheck, PortableRecordPrintCheck>(); // 検査結果の側（Orders）の取り込みが、印刷の指す結び付けを確かめる（documents.md 7.4.4）

        // 文書の取り込みが、差し込んだ予診の値と、様式の欄の測定の項目を照らす（documents.md 11節、#550）。
        services.AddTenantScopedDbContext<RecordsDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", RecordsModule.Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.AddScoped<RecordStore>();
        services.AddScoped<PreinterviewStore>();
        services.AddScoped<IQuotablePreinterviewValues, QuotablePreinterviewValues>();
        services.AddScoped<IMeasurementItemCatalog, MeasurementItemCatalog>();
        services.AddScoped<IRecordVersionLabUses, RecordVersionLabUses>(); // Orders の LabResultStore が使う（文書の取り込みが検査結果の値の状態を照らす。取消の知らせには使わない）
        return services;
    }
}

/// <summary>
/// 診療録（tenant-export.md 4.2節・5.3節）。確定前の下書きも、確定した後の下書きの行も書き出す。確定した版は書き出したまま入れる
/// （取り込み先でも zero_app には UPDATE・DELETE がない。ADR-0024）。
/// 取り込みでは、記録の受付と患者の組み合わせ、確定した時点の患者の基本情報の版、作成者・確定者の時点の職種を確かめる（3.3節の (A)(B)）。
/// </summary>
internal sealed partial class RecordsPortableSection(
    IUnitOfWork unitOfWork, ITenantContext tenantContext, IPortableStaffCheck staffCheck, IPortablePatientCheck patientCheck, IPortableEncounterCheck encounterCheck)
    : ITenantPortableSection
{
    internal static readonly PortableItemType Record = new("records.clinical_record", "records/clinical_record.ndjson",
        [
            "id", "patientId", "recordContext", "encounterId", "recordType", "author", "createdAt", "createRequestId", "rewriteOfRecordId", "rewriteOfPatientId",
            "addendumOfRecordId", "addendumOfVersionId", "addendumOfVersionNumber", "nutritionRequestId", "nutritionRequestedBy",
        ],
        FieldsSinceFormatVersion: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["addendumOfRecordId"] = RecordsPortability.AddendumSinceFormatVersion,
            ["addendumOfVersionId"] = RecordsPortability.AddendumSinceFormatVersion,
            ["addendumOfVersionNumber"] = RecordsPortability.AddendumSinceFormatVersion,
            ["nutritionRequestId"] = RecordsPortability.NutritionSinceFormatVersion,
            ["nutritionRequestedBy"] = RecordsPortability.NutritionSinceFormatVersion,
        });

    private static readonly Dictionary<string, int> GuidanceFieldsSince = new(StringComparer.Ordinal)
    {
        ["guidanceMinutes"] = RecordsPortability.NutritionSinceFormatVersion,
        ["guidanceForm"] = RecordsPortability.NutritionSinceFormatVersion,
    };

    internal static readonly PortableItemType Draft = new("records.record_draft", "records/record_draft.ndjson",
    [
        "recordId", "versionNumber", "attemptNumber", "previousAttemptNumber", "patientId", "author", "subjective", "objective", "assessment", "plan", "clinicalAt",
        "revision", "lastDraftedAt", "finalizedVersionId", "baseVersionId", "baseVersionNumber", "correctionReason", "createRequestId", "guidanceMinutes", "guidanceForm",
    ], FieldsSinceFormatVersion: GuidanceFieldsSince);

    internal static readonly PortableItemType Version = new("records.record_version", "records/record_version.ndjson",
    [
        "id", "recordId", "patientId", "versionNumber", "supersedesVersionId", "supersedesVersionNumber", "correctionReason", "subjective", "objective", "assessment",
        "plan", "clinicalAt", "lastDraftedAt", "author", "finalizedAt", "finalizedBy", "patientDemographicsVersion", "finalizedFromRevision", "finalizeRequestId",
        "guidanceMinutes", "guidanceForm",
    ], FieldsSinceFormatVersion: GuidanceFieldsSince);

    // 取消と下書きの破棄（#422、record-corrections.md 13節）。取消の行を書き出さないと、取り込んだ先で取消した記録が生きた記録として戻る。
    internal static readonly PortableItemType Voiding = new("records.record_voiding", "records/record_voiding.ndjson",
        ["recordId", "patientId", "author", "voidedVersionId", "voidedVersionNumber", "reason", "voidedBy", "voidedAt", "voidRequestId"]);

    internal static readonly PortableItemType Discard = new("records.record_draft_discard", "records/record_draft_discard.ndjson",
        ["recordId", "versionNumber", "attemptNumber", "patientId", "author", "reason", "discardedBy", "discardedAt"]);

    private static readonly string[] Content = ["subjective", "objective", "assessment", "plan", "clinicalAt", "lastDraftedAt"];

    public string Section => "records";

    public IReadOnlyList<PortableItemType> ItemTypes { get; } =
        [
            Record, Draft, Version, Voiding, Discard, MeasurementItem, MeasurementItemChange, Preinterview, PreinterviewVersion, PreinterviewMeasurement, PreinterviewVoiding,
            NutritionRead, NutritionVoidAck, Template, TemplateItem, TemplateChoice, DraftQuotation, VersionQuotation, VersionPrint, VersionPrintLabLink,
        ];

    public async Task ExportAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, Record, """
            SELECT id, patient_id, record_context, encounter_id, record_type, author, created_at, create_request_id, rewrite_of_record_id, rewrite_of_patient_id,
                   addendum_of_record_id, addendum_of_version_id, addendum_of_version_number, nutrition_request_id, nutrition_requested_by
            FROM records.clinical_record WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, Draft, """
            SELECT record_id, version_number, attempt_number, previous_attempt_number, patient_id, author, subjective, objective, assessment, plan, clinical_at,
                   revision, last_drafted_at, finalized_version_id, base_version_id, base_version_number, correction_reason, create_request_id, guidance_minutes, guidance_form
            FROM records.record_draft WHERE tenant_id = @tenant ORDER BY record_id, version_number, attempt_number
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, Version, """
            SELECT id, record_id, patient_id, version_number, supersedes_version_id, supersedes_version_number, correction_reason, subjective, objective, assessment,
                   plan, clinical_at, last_drafted_at, author, finalized_at, finalized_by, patient_demographics_version, finalized_from_revision, finalize_request_id,
                   guidance_minutes, guidance_form
            FROM records.record_version WHERE tenant_id = @tenant ORDER BY record_id, version_number
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, Voiding, """
            SELECT record_id, patient_id, author, voided_version_id, voided_version_number, reason, voided_by, voided_at, void_request_id
            FROM records.record_voiding WHERE tenant_id = @tenant ORDER BY record_id
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, Discard, """
            SELECT record_id, version_number, attempt_number, patient_id, author, reason, discarded_by, discarded_at
            FROM records.record_draft_discard WHERE tenant_id = @tenant ORDER BY record_id, version_number, attempt_number
            """, cancellationToken);
        await ExportPreinterviewsAsync(writer, cancellationToken);
        await ExportNutritionAsync(writer, cancellationToken);
        await ExportRecordTemplatesAsync(writer, cancellationToken);
        await ExportQuotationsAsync(writer, cancellationToken);
        await ExportPrintsAsync(writer, cancellationToken);
    }

    /// <summary>
    /// ファイルの中だけで決まる取消・書き直しの決まり（#422、record-corrections.md 13節）を、何も書く前に確かめる：取消は記録の最新の版を指し、
    /// 書き直しの記録は、ファイルにある取消（同じ患者・同じ書き手）を指す。元の DB では起きない形なので拒む。
    /// 測定の項目の名前と変更の履歴の照らし（#1244、preinterview.md 17.6）もここで確かめる。
    /// </summary>
    public Task ValidateAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var latest = new Dictionary<Guid, (int Number, Guid Id)>();
        foreach (var row in reader.Rows(Version))
        {
            var record = row.Uuid("recordId");
            var number = row.Number32("versionNumber");
            if (!latest.TryGetValue(record, out var known) || known.Number < number)
            {
                latest[record] = (number, row.Uuid("id"));
            }
        }

        var voidings = new Dictionary<Guid, (Guid Patient, Guid Author)>();
        foreach (var row in reader.Rows(Voiding))
        {
            var record = row.Uuid("recordId");
            if (!latest.TryGetValue(record, out var known) || known.Number != row.Number32("voidedVersionNumber") || known.Id != row.Uuid("voidedVersionId"))
            {
                throw row.Violation("voidedVersionId", "records.voiding_not_latest_version");
            }

            voidings[record] = (row.Uuid("patientId"), row.Uuid("author"));
        }

        // 追記（#548、record-addenda.md 10節）：元の記録はファイルにある医師の SOAP の記録で、患者・受付が同じ。指す版は元の記録の版。
        // 取消した元の記録に、生きている追記（取消しておらず、版があるか版1の下書きを破棄していないもの）が残らない。どれも元の DB では起きない形。
        // 同じ ID の重なりは取り込み（value.duplicate）で拒むので、ここでは最初の行を使う。
        var recordRows = new Dictionary<Guid, PortableRow>();
        foreach (var row in reader.Rows(Record))
        {
            recordRows.TryAdd(row.Uuid("id"), row);
        }

        var versionsById = new Dictionary<Guid, (Guid Record, int Number)>();
        foreach (var row in reader.Rows(Version))
        {
            versionsById.TryAdd(row.Uuid("id"), (row.Uuid("recordId"), row.Number32("versionNumber")));
        }

        var discardedFirst = reader.Rows(Discard).Where(r => r.Number32("versionNumber") == 1).Select(r => r.Uuid("recordId")).ToHashSet();
        foreach (var row in recordRows.Values)
        {
            if (row.NullableUuid("addendumOfRecordId") is not { } original)
            {
                continue;
            }

            if (!recordRows.TryGetValue(original, out var originalRow) || originalRow.Text("recordType") != RecordCodes.PhysicianSoap
                || originalRow.Uuid("patientId") != row.Uuid("patientId") || originalRow.NullableUuid("encounterId") != row.NullableUuid("encounterId")
                || originalRow.Text("recordContext") != row.Text("recordContext"))
            {
                throw row.Violation("addendumOfRecordId", "records.addendum_original_mismatch");
            }

            if (row.NullableUuid("addendumOfVersionId") is not { } version || !versionsById.TryGetValue(version, out var known)
                || known.Record != original || row.IsNull("addendumOfVersionNumber") || known.Number != row.Number32("addendumOfVersionNumber"))
            {
                throw row.Violation("addendumOfVersionId", "records.addendum_version_mismatch");
            }

            var addendum = row.Uuid("id");
            var live = !voidings.ContainsKey(addendum) && (latest.ContainsKey(addendum) || !discardedFirst.Contains(addendum));
            if (live && voidings.ContainsKey(original))
            {
                throw row.Violation("addendumOfRecordId", "records.voided_original_has_live_addendum");
            }
        }

        foreach (var row in reader.Rows(Record))
        {
            if (row.NullableUuid("rewriteOfRecordId") is { } source
                && (!voidings.TryGetValue(source, out var voiding) || row.NullableUuid("rewriteOfPatientId") != voiding.Patient || row.Uuid("author") != voiding.Author))
            {
                throw row.Violation("rewriteOfRecordId", "records.rewrite_source_not_voided");
            }
        }

        ValidateMeasurementItemNames(reader);
        return Task.CompletedTask;
    }

    public async Task ImportAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var staffUses = new List<(PortableRow Row, string Field, PortableStaffUse Use)>();

        // ---- (A) 記録の受付と患者の組み合わせ ----
        var records = new Dictionary<RecordId, (PortableRow Row, PatientId Patient, EncounterId? Encounter, StaffId Author)>();
        foreach (var row in reader.Rows(Record))
        {
            var id = row.Id<RecordId>("id");
            var author = row.Id<StaffId>("author");
            if (!records.TryAdd(id, (row, row.Id<PatientId>("patientId"), row.NullableId<EncounterId>("encounterId"), author)))
            {
                throw row.Violation("id", "value.duplicate");
            }

            staffUses.Add((row, "author", new PortableStaffUse(author, At(row.Timestamp("createdAt")), WriteOperationOf(row))));
        }

        var facts = await encounterCheck.GetAsync(records.Values.Where(r => r.Encounter is not null).Select(r => r.Encounter!.Value).ToList(), cancellationToken);
        foreach (var (_, r) in records)
        {
            if (r.Encounter is not { } encounter)
            {
                continue; // 受付に結び付かない記録は、DB の CHECK（record_context）が今は許さない
            }

            if (!facts.TryGetValue(encounter, out var fact))
            {
                throw r.Row.Violation("encounterId", "reference.missing");
            }

            // 記録の患者は、受付の患者と同じ（通常の書き込みは、記録の患者を受付から決める。3.3節の (A)）。
            if (fact.Patient != r.Patient)
            {
                throw r.Row.Violation("patientId", "reference.patient_mismatch");
            }

        }

        var versions = new List<(PortableRow Row, RecordVersionId Id, RecordId Record, int Number, StaffId Author, StaffId FinalizedBy, DateTime FinalizedAt)>();
        foreach (var row in reader.Rows(Version))
        {
            var record = RequireRecord(row, records);
            if (row.Id<PatientId>("patientId") != records[record].Patient)
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }

            var finalizedAt = row.Timestamp("finalizedAt");
            var author = row.Id<StaffId>("author");
            var finalizedBy = row.Id<StaffId>("finalizedBy");
            versions.Add((row, row.Id<RecordVersionId>("id"), record, row.Number32("versionNumber"), author, finalizedBy, finalizedAt));
            staffUses.Add((row, "finalizedBy", new PortableStaffUse(finalizedBy, At(finalizedAt), WriteOperationOf(records[record].Row))));
            staffUses.Add((row, "author", new PortableStaffUse(author, At(finalizedAt), WriteOperationOf(records[record].Row))));
        }

        // 確定した時点の患者の基本情報の版：その患者の版で（別の患者の版でない）、確定の時点以前に記録されたもの（3.3節の (A)、ADR-0022）。
        var demographics = await patientCheck.CheckDemographicsAsync(
            versions.Select(v => (records[v.Record].Patient, v.Row.Number32("patientDemographicsVersion"), At(v.FinalizedAt))).ToList(), cancellationToken);
        for (var i = 0; i < versions.Count; i++)
        {
            if (demographics[i] != PortableDemographicsCheckResult.Ok)
            {
                throw versions[i].Row.Violation("patientDemographicsVersion",
                    demographics[i] == PortableDemographicsCheckResult.Missing ? "reference.missing" : "records.demographics_after_finalized");
            }
        }

        var drafts = new List<(PortableRow Row, RecordId Record, int Number, StaffId Author, RecordVersionId? Finalized)>();
        foreach (var row in reader.Rows(Draft))
        {
            var record = RequireRecord(row, records);
            if (row.Id<PatientId>("patientId") != records[record].Patient)
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }

            var author = row.Id<StaffId>("author");
            drafts.Add((row, record, row.Number32("versionNumber"), author, row.NullableId<RecordVersionId>("finalizedVersionId")));
            staffUses.Add((row, "author", new PortableStaffUse(author, At(row.Timestamp("lastDraftedAt")), WriteOperationOf(records[record].Row))));
        }

        // 取消・破棄（#422、13節）：時点の職種は医師、取消・破棄した職員は書き手（DB の CHECK も守る）。
        var voidings = new Dictionary<RecordId, PortableRow>();
        foreach (var row in reader.Rows(Voiding))
        {
            var record = RequireRecord(row, records);
            if (!voidings.TryAdd(record, row))
            {
                throw row.Violation("recordId", "value.duplicate");
            }

            staffUses.Add((row, "voidedBy", new PortableStaffUse(row.Id<StaffId>("voidedBy"), At(row.Timestamp("voidedAt")), WriteOperationOf(records[record].Row))));
        }

        var discards = new List<(PortableRow Row, RecordId Record, int Number, int Attempt)>();
        foreach (var row in reader.Rows(Discard))
        {
            var record = RequireRecord(row, records);
            discards.Add((row, record, row.Number32("versionNumber"), row.Number32("attemptNumber")));
            staffUses.Add((row, "discardedBy", new PortableStaffUse(row.Id<StaffId>("discardedBy"), At(row.Timestamp("discardedAt")), WriteOperationOf(records[record].Row))));
        }

        // 栄養指導の記録（#538、nutrition-records.md 10節）：時間・形・依頼の列の (V)、既読・取消の確かめの (O)。
        CheckNutritionColumns(records.ToDictionary(r => r.Key, r => r.Value.Row), versions.Select(v => (v.Row, v.Record)), drafts.Select(d => (d.Row, d.Record)));
        var nutrition = ReadNutritionRows(reader, records.ToDictionary(r => r.Key, r => r.Value.Row),
            versions.ToDictionary(v => v.Id, v => (v.Row, v.Record, v.Number, v.FinalizedAt)), voidings);

        // 取り消した受付には生きている記録がない（visit-flow.md 6.1・6.3節、record-corrections.md 6.6：記録がすべて取消・破棄された受付は取り消せる）。
        foreach (var (id, r) in records)
        {
            if (r.Encounter is { } encounter && facts[encounter].Cancelled)
            {
                var hasVersion = versions.Any(v => v.Record == id);
                var liveDraft = drafts.Any(d => d.Record == id && d.Finalized is null
                    && !discards.Any(x => x.Record == id && x.Number == d.Number && x.Attempt == d.Row.Number32("attemptNumber")));
                if (liveDraft || (hasVersion && !voidings.ContainsKey(id)))
                {
                    throw r.Row.Violation("encounterId", "records.record_on_cancelled_encounter");
                }
            }
        }

        // 記録の版の印刷（#550 の D、documents.md 7.4.4）
        var printableVersions = new Dictionary<RecordVersionId, (RecordId Record, PatientId Patient)>();
        foreach (var version in versions)
        {
            if (!printableVersions.TryAdd(version.Id, (version.Record, records[version.Record].Patient)))
            {
                throw version.Row.Violation("id", "value.duplicate");
            }
        }

        var prints = ReadPrints(reader, printableVersions, staffUses);

        // ---- (A)(B) 作成者・確定者が、その時点に医師の記録を書ける職種の、いまの医療機関の職員 ----
        await staffCheck.RequireAllAsync(staffUses, cancellationToken);

        // ---- (B) 同じ記録の中の決まり（通常の書き込みのアプリの判断で、DB の制約にないもの。設計メモ 3.3節の (B) の一覧） ----
        var versionById = versions.ToDictionary(v => v.Id);
        foreach (var draft in drafts)
        {
            // 下書きを保存・確定できるのは、その記録の作成者だけ（RecordsEndpoints の NotDraftAuthor）。
            if (draft.Author != records[draft.Record].Author)
            {
                throw draft.Row.Violation("author", "records.draft_author_not_record_author");
            }

            if (draft.Finalized is { } finalized)
            {
                // 確定した版は、その下書きの内容・版の番号・revision をそのまま写したもの（RecordsEndpoints の確定）。
                if (!versionById.TryGetValue(finalized, out var version) || version.Record != draft.Record || version.Number != draft.Number
                    || version.Row.Number32("finalizedFromRevision") != draft.Row.Number32("revision")
                    || Content.Any(f => version.Row.NullableText(f) != draft.Row.NullableText(f))
                    || GuidanceMinutesOf(version.Row) != GuidanceMinutesOf(draft.Row) || GuidanceFormOf(version.Row) != GuidanceFormOf(draft.Row))
                {
                    throw draft.Row.Violation("finalizedVersionId", "records.version_differs_from_draft");
                }
            }
        }

        // O欄への引用（#535、record-quotations.md 9.2）
        var quotations = ReadQuotations(reader, records.ToDictionary(r => r.Key, r => r.Value.Row), DraftsByAttempt(), versions.ToDictionary(v => v.Id, v => (v.Row, v.Record)));

        foreach (var version in versions)
        {
            if (version.FinalizedBy != version.Author || version.Author != records[version.Record].Author)
            {
                throw version.Row.Violation("finalizedBy", "records.finalizer_not_author");
            }

            if (!drafts.Any(d => d.Finalized == version.Id))
            {
                throw version.Row.Violation("id", "records.version_without_draft");
            }

            // 診療の日時は受付の診療日の中（確定の判断 clinical-at-outside-service-date）。追記は照らさない（後から別の日に書く。record-addenda.md 3.5・10節）。
            if (records[version.Record].Row.Text("recordType") != RecordCodes.PhysicianAddendum && records[version.Record].Encounter is { } encounter
                && RecordStore.ServiceDateOf(At(version.Row.Timestamp("clinicalAt"))) != facts[encounter].ServiceDate)
            {
                throw version.Row.Violation("clinicalAt", "records.clinical_at_outside_service_date");
            }
        }

        // ---- 入れる（外部キーとトリガーの向き。record-corrections.md 13節） ----
        // 予診と測定の項目（#531、preinterview.md 14節）は、記録の引用が測定値を指すので記録より先に入れる（record-quotations.md 9.1）。
        // 記録ごとに、記録 → 版の番号・試みの順に、下書き・破棄・版（次の試みは前の試みの破棄を、訂正の下書きは元の版を指す）→ 取消。書き直しの記録は写す元の取消を指すので、
        // 書き直しでない記録を先に入れ、書き直しの記録は作った順（生きている書き直しは、前の書き直しが死んだ後にしか作れないため）に入れる。
        // 元の DB で起きない形（取消の後の版など）は、DB の制約・トリガーが止める（取り込みが止まってよい）。
        // 追記（#548、record-addenda.md 10節）は、元の記録の版・下書きの後に入れ（外部キーの向き）、元の記録の取消は追記の取消・破棄の後に入れる
        // （元の取消のトリガーは生きている追記があると拒み、追記の INSERT のトリガーは取消した元を拒む）。追記は作成の順に入れる。
        await ImportPreinterviewsAsync(reader, cancellationToken);
        var order = records.Where(r => r.Value.Row.NullableId<RecordId>("rewriteOfRecordId") is null && r.Value.Row.NullableId<RecordId>("addendumOfRecordId") is null)
            .OrderBy(r => r.Key.Value)
            .Concat(records.Where(r => r.Value.Row.NullableId<RecordId>("rewriteOfRecordId") is not null)
                .OrderBy(r => r.Value.Row.Timestamp("createdAt")).ThenBy(r => r.Key.Value));
        var addendaByOriginal = records.Where(r => r.Value.Row.NullableId<RecordId>("addendumOfRecordId") is not null)
            .GroupBy(r => r.Value.Row.Id<RecordId>("addendumOfRecordId"))
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.Value.Row.Timestamp("createdAt")).ThenBy(r => r.Key.Value).ToList());
        foreach (var (originalId, addendaOfOriginal) in addendaByOriginal)
        {
            if (!records.TryGetValue(originalId, out var originalRecord) || originalRecord.Row.NullableId<RecordId>("addendumOfRecordId") is not null)
            {
                // 検証（ValidateAsync）が先に止める形。元のない追記・追記への追記を、入れずに止める。
                throw addendaOfOriginal[0].Value.Row.Violation("addendumOfRecordId", "records.addendum_original_mismatch");
            }
        }

        foreach (var (id, r) in order)
        {
            await InsertRecordAsync(id, r);
            foreach (var (addendumId, addendum) in addendaByOriginal.GetValueOrDefault(id) ?? [])
            {
                await InsertRecordAsync(addendumId, addendum);
                await InsertVoidingAsync(addendumId);
            }

            await InsertVoidingAsync(id);
        }

        await InsertPrintsAsync(prints, cancellationToken); // 版の後。取消した記録の印刷も入る（取消の前に刷れる）

        Dictionary<(RecordId Record, int Number, int Attempt), DraftFacts> DraftsByAttempt()
        {
            var byAttempt = new Dictionary<(RecordId Record, int Number, int Attempt), DraftFacts>();
            foreach (var d in drafts)
            {
                if (!byAttempt.TryAdd((d.Record, d.Number, d.Row.Number32("attemptNumber")), new DraftFacts(d.Row, d.Author, d.Finalized)))
                {
                    throw d.Row.Violation("attemptNumber", "value.duplicate");
                }
            }

            return byAttempt;
        }

        async Task InsertRecordAsync(RecordId id, (PortableRow Row, PatientId Patient, EncounterId? Encounter, StaffId Author) r)
        {
            await Exec("""
                INSERT INTO records.clinical_record
                  (id, tenant_id, patient_id, record_context, encounter_id, record_type, author, created_at, create_request_id, rewrite_of_record_id, rewrite_of_patient_id,
                   addendum_of_record_id, addendum_of_version_id, addendum_of_version_number, nutrition_request_id, nutrition_requested_by)
                VALUES (@id, @tenant, @patient, @context, @encounter, @type, @author, @at, @request, @rewriteOf, @rewriteOfPatient, @addendumOf, @addendumOfVersion,
                        @addendumOfVersionNumber, @nutritionRequest, @nutritionRequestedBy)
                """, cancellationToken, ("id", id.Value), ("patient", r.Patient.Value), ("context", r.Row.Text("recordContext")), ("encounter", r.Encounter?.Value),
                ("type", r.Row.Text("recordType")), ("author", r.Author.Value), ("at", r.Row.Timestamp("createdAt")), ("request", r.Row.Uuid("createRequestId")),
                ("rewriteOf", r.Row.NullableId<RecordId>("rewriteOfRecordId")?.Value), ("rewriteOfPatient", r.Row.NullableId<PatientId>("rewriteOfPatientId")?.Value),
                ("addendumOf", r.Row.NullableId<RecordId>("addendumOfRecordId")?.Value), ("addendumOfVersion", r.Row.NullableId<RecordVersionId>("addendumOfVersionId")?.Value),
                ("addendumOfVersionNumber", NullableNumber(r.Row, "addendumOfVersionNumber")),
                ("nutritionRequest", NullableUuidOf(r.Row, "nutritionRequestId")), ("nutritionRequestedBy", NullableUuidOf(r.Row, "nutritionRequestedBy")));

            // 下書きは確定の印なしで入れ、引用（と破棄）を入れてから、その下書きを確定した版の引用 → 版 → 確定の印の順に入れる。DB のトリガーが、閉じた下書きへの引用と、
            // 既にある版への引用を拒むため（record-quotations.md 9.1 の (a)）。訂正の下書きは元の版を指すので、版の番号・試みの順に進める。
            foreach (var d in drafts.Where(d => d.Record == id).OrderBy(d => d.Number).ThenBy(d => d.Row.Number32("attemptNumber")))
            {
                var row = d.Row;
                var attempt = row.Number32("attemptNumber");
                await Exec("""
                    INSERT INTO records.record_draft
                      (tenant_id, record_id, version_number, attempt_number, previous_attempt_number, patient_id, author, subjective, objective, assessment, plan,
                       clinical_at, revision, last_drafted_at, finalized_version_id, base_version_id, base_version_number, correction_reason, create_request_id,
                       guidance_minutes, guidance_form)
                    VALUES (@tenant, @record, @number, @attempt, @previous, @patient, @author, @s, @o, @a, @p, @clinical, @revision, @drafted, NULL,
                            @base, @baseNumber, @reason, @request, @minutes, @form)
                    """, cancellationToken, ("record", d.Record.Value), ("number", d.Number), ("attempt", (short)attempt),
                    ("previous", NullableNumber(row, "previousAttemptNumber") is { } previous ? (short)previous : null),
                    ("patient", records[d.Record].Patient.Value), ("author", d.Author.Value),
                    ("s", row.Text("subjective")), ("o", row.Text("objective")), ("a", row.Text("assessment")), ("p", row.Text("plan")),
                    ("clinical", row.Timestamp("clinicalAt")), ("revision", row.Number32("revision")), ("drafted", row.Timestamp("lastDraftedAt")),
                    ("base", row.NullableId<RecordVersionId>("baseVersionId")?.Value),
                    ("baseNumber", NullableNumber(row, "baseVersionNumber")), ("reason", row.NullableText("correctionReason")),
                    ("request", row.NullableUuid("createRequestId")), ("minutes", GuidanceMinutesOf(row)), ("form", GuidanceFormOf(row)));
                await InsertDraftQuotationsAsync(quotations, d.Record, d.Number, attempt, cancellationToken);

                foreach (var x in discards.Where(x => x.Record == id && x.Number == d.Number && x.Attempt == attempt))
                {
                    await Exec("""
                        INSERT INTO records.record_draft_discard (tenant_id, record_id, version_number, attempt_number, patient_id, author, reason, discarded_by, discarded_at)
                        VALUES (@tenant, @record, @number, @attempt, @patient, @author, @reason, @by, @at)
                        """, cancellationToken, ("record", id.Value), ("number", x.Number), ("attempt", (short)x.Attempt), ("patient", x.Row.Id<PatientId>("patientId").Value),
                        ("author", x.Row.Id<StaffId>("author").Value), ("reason", x.Row.Text("reason")), ("by", x.Row.Id<StaffId>("discardedBy").Value),
                        ("at", x.Row.Timestamp("discardedAt")));
                }

                if (d.Finalized is { } finalized)
                {
                    await InsertVersionAsync(versionById[finalized]);
                    await Exec("""
                        UPDATE records.record_draft SET finalized_version_id = @finalized
                        WHERE tenant_id = @tenant AND record_id = @record AND version_number = @number AND attempt_number = @attempt
                        """, cancellationToken, ("finalized", finalized.Value), ("record", d.Record.Value), ("number", d.Number), ("attempt", (short)attempt));
                }
            }

            await InsertNutritionReadsAsync(nutrition, id, cancellationToken);
        }

        async Task InsertVersionAsync((PortableRow Row, RecordVersionId Id, RecordId Record, int Number, StaffId Author, StaffId FinalizedBy, DateTime FinalizedAt) v)
        {
            var row = v.Row;
            await InsertVersionQuotationsAsync(quotations, v.Record, v.Id, cancellationToken);
            await Exec("""
                INSERT INTO records.record_version
                  (id, tenant_id, record_id, patient_id, version_number, supersedes_version_id, supersedes_version_number, correction_reason, subjective, objective,
                   assessment, plan, clinical_at, last_drafted_at, author, finalized_at, finalized_by, patient_demographics_version, finalized_from_revision, finalize_request_id,
                   guidance_minutes, guidance_form)
                VALUES (@id, @tenant, @record, @patient, @number, @supersedes, @supersedesNumber, @reason, @s, @o, @a, @p, @clinical, @drafted, @author, @at, @by,
                        @demographics, @revision, @request, @minutes, @form)
                """, cancellationToken, ("id", v.Id.Value), ("record", v.Record.Value), ("patient", records[v.Record].Patient.Value), ("number", v.Number),
                ("supersedes", row.NullableId<RecordVersionId>("supersedesVersionId")?.Value), ("supersedesNumber", NullableNumber(row, "supersedesVersionNumber")),
                ("reason", row.NullableText("correctionReason")),
                ("s", row.Text("subjective")), ("o", row.Text("objective")), ("a", row.Text("assessment")), ("p", row.Text("plan")),
                ("clinical", row.Timestamp("clinicalAt")), ("drafted", row.Timestamp("lastDraftedAt")), ("author", v.Author.Value), ("at", v.FinalizedAt),
                ("by", v.FinalizedBy.Value), ("demographics", row.Number32("patientDemographicsVersion")), ("revision", row.Number32("finalizedFromRevision")),
                ("request", row.Uuid("finalizeRequestId")), ("minutes", GuidanceMinutesOf(row)), ("form", GuidanceFormOf(row)));
        }

        async Task InsertVoidingAsync(RecordId id)
        {
            if (voidings.TryGetValue(id, out var voiding))
            {
                await Exec("""
                    INSERT INTO records.record_voiding
                      (tenant_id, record_id, patient_id, author, voided_version_id, voided_version_number, reason, voided_by, voided_at, void_request_id)
                    VALUES (@tenant, @record, @patient, @author, @version, @number, @reason, @by, @at, @request)
                    """, cancellationToken, ("record", id.Value), ("patient", voiding.Id<PatientId>("patientId").Value), ("author", voiding.Id<StaffId>("author").Value),
                    ("version", voiding.Id<RecordVersionId>("voidedVersionId").Value), ("number", voiding.Number32("voidedVersionNumber")),
                    ("reason", voiding.Text("reason")), ("by", voiding.Id<StaffId>("voidedBy").Value), ("at", voiding.Timestamp("voidedAt")),
                    ("request", voiding.Uuid("voidRequestId")));
                await InsertNutritionVoidAckAsync(nutrition, id, cancellationToken); // 取消の確かめは取消の後（外部キーの向き）
            }
        }

        // 下書きのない破棄の行は、外部キーで入らない（ファイルの食い違い）。
        if (discards.FirstOrDefault(x => !drafts.Any(d => d.Record == x.Record && d.Number == x.Number && d.Row.Number32("attemptNumber") == x.Attempt)) is { Row: not null } orphan)
        {
            throw orphan.Row.Violation("attemptNumber", "reference.missing");
        }

        // 記録のひな形（#547、record-templates.md 9節）。記録はひな形を指さないので順は問わない。
        await ImportRecordTemplatesAsync(reader, cancellationToken);
    }

    private static int? NullableNumber(PortableRow row, string field) => row.IsNull(field) ? null : row.Number32(field);

    private static DateTimeOffset At(DateTime utc) => new(utc, TimeSpan.Zero);

    private static RecordId RequireRecord<T>(PortableRow row, Dictionary<RecordId, T> records)
    {
        var id = row.Id<RecordId>("recordId");
        return records.ContainsKey(id) ? id : throw row.Violation("recordId", "reference.missing");
    }

    private Task Exec(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters) =>
        PortableSql.ExecuteAsync(unitOfWork, tenantContext, sql, cancellationToken, parameters);
}
